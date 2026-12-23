using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using Apap.Windows;

namespace Apap.Desktop;

internal sealed partial class Workbench
{
    internal string SessionRunState => _engine.View().State.ToString();
    internal bool HasSessionClient => File.Exists(_settings.GameExe);
    private int _loginPending = 1;
    private bool _interactive;
    internal volatile bool PreviewRequested;

    internal async Task MaintainAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(200));
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                try { Maintain(PreviewRequested); }
                catch (Exception error) { NoteFault(error); }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
    internal void ReleaseSessionInput() => _device.EmergencyRelease();

    internal async Task PreviewLease(bool interactive, CancellationToken token)
    {
        lock (_control)
        {
            if (!interactive) { _interactive = false; return; }
            if (_interactive) return;
            if (_hatchAlarm.Due != null || _closed) throw new DataError("session.guard.busy");
            _intent++; // Also invalidate a start still resolving its resources.
            _engine.Pause();
            _interactive = true;
        }
        // Wait for the input thread to process the revocation before admitting manual input.
        await _device.WaitForReleaseAsync(token);
    }

    internal void ConfirmTakeover()
    {
        lock (_control)
        {
            if (!_interactive || _closed) throw new DataError("error.cancelled");
            _engine.ConfirmTakeover();
        }
    }
}

internal sealed partial class SessionRpc
{
    public static async Task<int> WorkerAsync(string[] args, string root, string content)
    {
        if (args is not ["--next-child", var name, var parent, var session, "--data", _] ||
            !name.StartsWith("ApapNext-", StringComparison.Ordinal) || !Guid.TryParseExact(name[9..], "N", out _) ||
            !int.TryParse(parent, out int pid) || !int.TryParse(session, out int sid)) return 2;
        try
        {
            using var host = Process.GetProcessById(pid);
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, Options);
            using var urgent = new NamedPipeClientStream(".", name + "-stop", PipeDirection.InOut, Options);
            using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await Task.WhenAll(pipe.ConnectAsync(lifetime.Token), urgent.ConnectAsync(lifetime.Token));
            SessionPipe.Verify(host, sid, pipe, urgent);
            await ReadReady(pipe, lifetime.Token);
            using var ownership = LockData(root);
            await using var w = new Workbench(root, content, Program.Text, child: true);
            await Serve(w, pipe, urgent, lifetime);
            return 0;
        }
        catch (Exception error)
        {
            Trace.WriteLine(error);
            return 1;
        }
    }

    private static async Task Serve(Workbench w, Stream pipe, Stream urgent, CancellationTokenSource lifetime)
    {
        var token = lifetime.Token;
        using var output = new SemaphoreSlim(1, 1);
        using var images = new SemaphoreSlim(2, 2);
        var admission = new Lock();
        int epoch = 0;
        using var onLoss = token.Register(w.ReleaseSessionInput);

        async Task EmergencyLoop()
        {
            try
            {
                while (true)
                {
                    await ReadReady(urgent, token);
                    w.ReleaseSessionInput();
                    // Advance before admitting another start. Already admitted starts carry
                    // the previous Workbench intent, invalidated by SessionEmergency.
                    lock (admission)
                    {
                        epoch++;
                        w.SessionEmergency();
                    }
                }
            }
            finally { lifetime.Cancel(); }
        }

        async Task Reply(Request request, Result result, string? error = null)
        {
            try
            {
                await output.WaitAsync(token);
                try
                {
                    await Write(pipe, new Header(request.Id, result.Bytes.Length, result.Type, error), token);
                    if (result.Bytes.Length != 0) await pipe.WriteAsync(result.Bytes, token);
                }
                finally { output.Release(); }
            }
            catch (Exception) when (token.IsCancellationRequested) { }
            catch { lifetime.Cancel(); throw; }
        }

        async Task Dispatch(Request r, int intent, string? rejection)
        {
            var value = r.Value;
            var result = new Result([]);
            try
            {
                token.ThrowIfCancellationRequested();
                if (rejection != null || Environment.TickCount64 >= r.Until) throw new DataError(rejection ?? "error.cancelled");
                if (r.Op == "launchGame" && r.Epoch != Volatile.Read(ref epoch))
                    throw new DataError("error.cancelled");
                switch (r.Op)
                {
                    case "ping": result = new(Encoding.UTF8.GetBytes(w.SessionRunState)); break;
                    case "preview": await w.PreviewLease(value.GetBoolean(), token); break;
                    case "previewReady": w.ConfirmTakeover(); break;
                    case "launchGame":
                        w.LaunchSessionGame();
                        break;
                    case "tick":
                        if (value.GetProperty("paint").GetBoolean())
                            result = new(JsonSerializer.SerializeToUtf8Bytes(new { @event = "tick", data = w.Snapshot(true) }, JsonFile.Options));
                        break;
                    case "invoke":
                        string command = value.GetProperty("command").GetString()!;
                        var data = await w.InvokeAsync(command, value.GetProperty("body"),
                            value.TryGetProperty("file", out var file) ? file.GetString() : null, intent, token);
                        result = new(JsonSerializer.SerializeToUtf8Bytes(new { id = value.GetProperty("id"), ok = true, data }, JsonFile.Options));
                        break;
                    case "image":
                        await images.WaitAsync(token);
                        try
                        {
                            if (Environment.TickCount64 >= r.Until) throw new DataError("error.cancelled");
                            result = await Render(w, new Uri(value.GetString()!), token);
                            await Reply(r, result);
                            return;
                        }
                        finally { images.Release(); }
                    case "stop" or "pause" or "resume" or "emergency": break;
                    default: throw new InvalidDataException();
                }
            }
            catch (Exception error)
            {
                if (token.IsCancellationRequested) return;
                string key = w.NoteFault(error);
                if (r.Op == "launchGame") result = new(Encoding.UTF8.GetBytes(key));
                else if (r.Op == "invoke")
                    result = new(JsonSerializer.SerializeToUtf8Bytes(new { id = value.GetProperty("id"), ok = false, error = key }));
                else { await Reply(r, result, key); return; }
            }
            await Reply(r, result);
        }

        var jobs = new List<Task> { Task.Run(EmergencyLoop), w.MaintainAsync(token) };
        bool stopped = false;
        try
        {
            lifetime.CancelAfter(TimeSpan.FromSeconds(30));
            await pipe.WriteAsync(new byte[] { 1 }, token);
            while (true)
            {
                var request = await Read<Request>(pipe, token);
                if (request.Op == "ping" && request.Until > Environment.TickCount64)
                    lifetime.CancelAfter(TimeSpan.FromSeconds(30));
                token.ThrowIfCancellationRequested();
                if (request.Op == "exit")
                {
                    w.ReleaseSessionInput();
                    // Stop before waiting for a potentially backlogged response stream.
                    w.Stop();
                    stopped = true;
                    await Reply(request, new([]));
                    return;
                }

                // Capture ordering synchronously, before scheduling slow WebView work.
                int intent = 0;
                string? rejection = null;
                if (request.Op == "tick") w.PreviewRequested = request.Value.GetProperty("preview").GetBoolean();
                if (request.Op is "invoke" or "pause" or "stop" or "resume" or "emergency")
                {
                    string command = request.Op == "invoke" ? request.Value.GetProperty("command").GetString()! : request.Op;
                    lock (admission)
                    {
                        if (request.Op == "emergency") w.SessionEmergency();
                        else if (command is "start" or "explore" or "resume" &&
                            (request.Epoch != epoch || Environment.TickCount64 >= request.Until)) rejection = "error.cancelled";
                        else try { intent = w.ReceiveControl(command); }
                        catch (DataError error) { rejection = error.Key; }
                    }
                }
                jobs.RemoveAll(job => job.IsCompletedSuccessfully);
                jobs.Add(Task.Run(() => Dispatch(request, intent, rejection)));
            }
        }
        finally
        {
            w.ReleaseSessionInput();
            if (!stopped) w.Stop(); // Includes hatch cancellation; invalidate starts before joining commands.
            lifetime.Cancel();
            try { await Task.WhenAll(jobs); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }
    }

    private static async Task<Result> Render(Workbench w, Uri uri, CancellationToken token)
    {
        if (uri.Scheme != "https" || uri.Host != "atlas.next.invalid" || !uri.IsDefaultPort) throw new UnauthorizedAccessException();
        string path = uri.AbsolutePath;
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        string? map = query["map"];
        static Result ImageResult((byte[] Bytes, string ContentType)? image) =>
            image is { } item ? new(item.Bytes, item.ContentType) : new([]);
        if (path.StartsWith("/cursors/", StringComparison.Ordinal) && path.EndsWith(".png", StringComparison.Ordinal))
            return ImageResult(await w.CursorImage(path[9..^4], token));
        if (path.StartsWith("/kibo/", StringComparison.Ordinal))
            return w.KiboImage(path) is { } bytes ? new(bytes, path.EndsWith(".jpg", StringComparison.Ordinal) ? "image/jpeg" : "image/png") : new([]);
        if (path == "/overview.jpg") return ImageResult(w.AtlasOverview(map));
        if (path == "/tile" && int.TryParse(query["z"], out int z) && int.TryParse(query["x"], out int x) && int.TryParse(query["y"], out int y))
            return ImageResult(w.AtlasTile(map, z, x, y));
        string? file = path switch
        {
            "/icons/egg.webp" or "/icons/special.webp" or "/icons/cursor-500185.png" or "/icons/cursor-500360.png" => w.IconPath(Path.GetFileName(path)),
            "/found.jpg" => w.FoundImage(query["name"] ?? ""),
            "/current.png" => w.AtlasPath(map),
            _ => null
        };
        if (file == null) return new([]);
        string type = Path.GetExtension(path) switch { ".jpg" => "image/jpeg", ".webp" => "image/webp", _ => "image/png" };
        return new(await File.ReadAllBytesAsync(file, token), type);
    }
}
