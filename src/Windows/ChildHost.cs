using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace Apap.Windows;

public sealed class ChildHost : IAsyncDisposable
{
    const string HostName = "apap_child_session_host.exe";
    static string HostPath => Path.Combine(AppContext.BaseDirectory, HostName);

    // Keep the entire self-contained entry point locked through the handshake.
    internal sealed class VerifiedHost : IDisposable
    {
        readonly List<FileStream> files = [];

        public VerifiedHost()
        {
            using var manifest = typeof(ChildHost).Assembly.GetManifestResourceStream("ChildHost.sha256")!;
            using var reader = new StreamReader(manifest);
            try
            {
                while (reader.ReadLine() is { } line)
                {
                    var path = Path.Combine(AppContext.BaseDirectory, line[66..]);
                    if (!File.Exists(path)) throw new FileNotFoundException("session.hostMissing", path);
                    var file = File.OpenRead(path);
                    files.Add(file);
                    if (Convert.ToHexString(SHA256.HashData(file)) != line[..64])
                        throw new InvalidDataException("session.hostHash");
                }
                if (files.Count != 4) throw new InvalidDataException("session.hostHash");
            }
            catch { Dispose(); throw; }
        }

        public void Dispose()
        {
            foreach (var file in files) file.Dispose();
        }
    }

    readonly SemaphoreSlim gate = new(1, 1);
    Connection? current;
    ChildView? view;
    bool disposed;

    public event Action<string>? Lost;

    static void CheckCompetitors(string path, int ownPid = 0)
    {
        string[] names = ["apap_child_session_host", Path.GetFileNameWithoutExtension(path)];
        foreach (var name in names.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var matches = Process.GetProcessesByName(name);
            try
            {
                if (matches.Any(p => p.Id != ownPid && !p.HasExited))
                    throw new InvalidOperationException("session.busy");
            }
            finally { foreach (var p in matches) p.Dispose(); }
        }
    }

    public async Task<int> ConnectAsync(CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (current != null) throw new InvalidOperationException("session.busy");
            var system = SessionEnvironment.CheckSystem();
            if (!system.Ok) throw new InvalidOperationException(system.Reason);
            Trace.TraceInformation("Child session: {0}, experimental={1}", system.Detail, system.Experimental);
            var path = HostPath;
            using var verified = new VerifiedHost();
            token.ThrowIfCancellationRequested();
            CheckCompetitors(path);
            using var parent = Process.GetCurrentProcess();
            var host = current = new Connection(path, reason => Lost?.Invoke(reason));
            try
            {
                var env = await host.SendAsync(new { cmd = "check_env" }, token).ConfigureAwait(false);
                if (!env.GetProperty("is_ready").GetBoolean())
                {
                    Trace.TraceError("Child host: {0}", env.GetProperty("diagnostics"));
                    throw new InvalidOperationException("session.environment");
                }
                if (HasChild(env))
                    throw new InvalidOperationException("session.busy");

                CheckCompetitors(path, host.Pid);
                int sid = await MuMuGuard.DuringConnectAsync(async () =>
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        // EOF drains the native command queue; it does not interrupt connect.
                        // Once sent, await its reply before acting on caller cancellation.
                        host.ConnectSent = true;
                        var result = await host.SendAsync(new
                        {
                            cmd = "connect", width = 1920, height = 1080, show_preview = false,
                            read_only = false, suppress_startup = true, logoff_on_exit = true
                        }, CancellationToken.None, 150).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        int id = result.GetProperty("session_id").GetInt32();
                        if (id <= 0 || id == parent.SessionId || result.GetProperty("state").GetString() != "connected")
                            throw new InvalidDataException("session.invalidId");
                        return id;
                    }
                    catch (Exception error)
                    {
                        await host.CloseAsync().ConfigureAwait(false);
                        if (system.Experimental && error.Message is "session.hostCommand" or "session.hostTimeout")
                            throw new IOException("session.homeConnectFailed", error);
                        throw;
                    }
                }, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                host.SessionId = sid;
                host.EnsureOnline();
                return sid;
            }
            catch (Exception failure)
            {
                try
                {
                    await host.CloseAsync().ConfigureAwait(false);
                    current = null;
                }
                catch (Exception error) when (failure.Message == "session.guardFailed")
                {
                    // Report restoration first; DisposeAsync will rethrow the cleanup failure.
                    Trace.TraceError("Host cleanup: {0}", error);
                }
                throw;
            }
        }
        finally { gate.Release(); }
    }

    static bool HasChild(JsonElement env)
    {
        var id = env.GetProperty("active_child_session_id");
        return id.ValueKind != JsonValueKind.Null && id.GetUInt32() > 0;
    }

    public async Task<int> LaunchAsync(int sid, string exe, string args, bool hidden, CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var host = Online();
            if (sid != host.SessionId) throw new ArgumentException("session.invalidId", nameof(sid));
            if (!Path.IsPathFullyQualified(exe) || !File.Exists(exe))
                throw new FileNotFoundException("session.exeMissing", exe);
            using var identity = WindowsIdentity.GetCurrent();
            var result = await host.SendAsync(new
            {
                cmd = "launch", session_id = sid, exe, args, cwd = Path.GetDirectoryName(exe),
                no_window = hidden, elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)
            }, token, 45).ConfigureAwait(false);
            int pid = (result.TryGetProperty("pid", out var id) ? id : result.GetProperty("process_id")).GetInt32();
            return pid > 0 ? pid : throw new InvalidDataException("session.launchFailed");
        }
        finally { gate.Release(); }
    }

    // Called on the owner dispatcher. Keep its context across both waits.
    public async Task ViewAsync(nint parent, nint browser, int x, int y, int width, int height, bool interactive,
        CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            if (width <= 0 || height <= 0) { DetachView(); return; }
            token.ThrowIfCancellationRequested();
            var host = Online();
            if (host.ScalingFailed) throw new IOException("session.scaleFailed");
            if (view?.Parent != parent || view.Browser != browser) DetachView();
            view ??= new ChildView(parent, browser, (uint)host.Pid);
            try { view.Place(x, y, width, height, interactive); }
            catch
            {
                DetachView();
                throw;
            }
        }
        finally { gate.Release(); }
    }

    void DetachView()
    {
        view?.Restore();
        view = null;
    }

    Connection Online()
    {
        var host = current ?? throw new InvalidOperationException("session.disconnected");
        host.EnsureOnline();
        return host;
    }

    public Task DisconnectAsync() => CloseAsync(false);
    public ValueTask DisposeAsync() => new(CloseAsync(true));

    async Task CloseAsync(bool dispose)
    {
        await gate.WaitAsync();
        try
        {
            disposed |= dispose;
            var host = current;
            try { DetachView(); }
            finally
            {
                if (host != null) await host.CloseAsync().ConfigureAwait(false);
                current = null;
                view = null;
            }
        }
        finally { gate.Release(); }
    }

    // One reader per process: events must still be consumed when no command is pending.
    sealed class Connection
    {
        readonly Process process;
        readonly Channel<JsonElement> replies = Channel.CreateUnbounded<JsonElement>();
        readonly Action<string> lost;
        int sequence, ended;
        Task? closing;
        public int Pid => process.Id;
        public bool ConnectSent;
        public volatile bool ScalingFailed;
        public volatile int SessionId;

        public Connection(string path, Action<string> lost)
        {
            this.lost = lost;
            var start = new ProcessStartInfo(path)
            {
                WorkingDirectory = Path.GetDirectoryName(path)!, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
                ArgumentList = { "--parent-pid", Environment.ProcessId.ToString() }
            };
            process = Process.Start(start) ?? throw new IOException("session.hostStart");
            _ = ReadAsync();
        }

        public void EnsureOnline()
        {
            if (Volatile.Read(ref ended) != 0) throw new IOException("session.disconnected");
        }

        void End()
        {
            if (Interlocked.Exchange(ref ended, 1) == 0 && SessionId > 0)
                _ = Task.Run(() => lost("session.disconnected"));
        }

        async Task ReadAsync()
        {
            try
            {
                while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
                {
                    var message = JsonSerializer.Deserialize<JsonElement>(line);
                    if (message.GetProperty("type").GetString() == "response")
                        replies.Writer.TryWrite(message);
                    else if (message.TryGetProperty("state", out var state) && state.GetString() == "disconnected")
                    {
                        Trace.TraceInformation("Child host: {0}", message);
                        End();
                    }
                    else if (message.TryGetProperty("level", out var level) && level.GetString() is "warning" or "error")
                    {
                        var detail = message.GetProperty("message").GetString();
                        if (detail?.StartsWith("RDP could not apply SmartSizing:", StringComparison.Ordinal) == true)
                            ScalingFailed = true;
                        Trace.TraceWarning("Child host: {0}", detail);
                    }
                }
            }
            catch (Exception error) { Trace.TraceError("Child host reader: {0}", error); }
            finally
            {
                End();
                replies.Writer.TryComplete();
            }
        }

        public async Task<JsonElement> SendAsync(object command, CancellationToken token, int seconds = 15)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(seconds));
            var request = JsonSerializer.SerializeToNode(command)!;
            int id = ++sequence;
            request["id"] = id;
            try
            {
                deadline.Token.ThrowIfCancellationRequested();
                await process.StandardInput.WriteLineAsync(request.ToJsonString().AsMemory(), deadline.Token)
                    .ConfigureAwait(false);
                while (true)
                {
                    var reply = await replies.Reader.ReadAsync(deadline.Token).ConfigureAwait(false);
                    // A timed-out command may still complete before its successor.
                    if (reply.GetProperty("id").GetInt32() != id) continue;
                    if (!reply.GetProperty("ok").GetBoolean())
                    {
                        Trace.TraceError("Child host {0}: {1}", request["cmd"], reply);
                        if (reply.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String)
                        {
                            if (message.GetString() == "Windows credential prompt was canceled.")
                                throw new IOException("session.credentialsCancelled");
                            if (message.GetString() == "session.system.unsupported")
                                throw new IOException("session.environment");
                        }
                        throw new IOException("session.hostCommand");
                    }
                    return reply.TryGetProperty("data", out var data) ? data : default;
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new TimeoutException("session.hostTimeout");
            }
        }

        // A failed cleanup stays failed for subsequent Disconnect/Dispose calls. An exited
        // process alone cannot establish that the session and its worker were logged off.
        public Task CloseAsync() => closing ??= ShutdownAsync();

        async Task ShutdownAsync()
        {
            Interlocked.Exchange(ref ended, 1);
            using (process)
            {
                try
                {
                    if (process.HasExited)
                    {
                        if (ConnectSent) throw new IOException("session.disconnected");
                        return;
                    }
                    if (ConnectSent)
                    {
                        await SendAsync(new { cmd = "disconnect", logoff = true }, CancellationToken.None, 20)
                            .ConfigureAwait(false);
                        // A failed native login can lose the session ID before disconnect.
                        var env = await SendAsync(new { cmd = "check_env" }, CancellationToken.None, 10)
                            .ConfigureAwait(false);
                        if (HasChild(env)) throw new IOException("session.busy");
                    }
                    await SendAsync(new { cmd = "shutdown", logoff = ConnectSent }, CancellationToken.None, 10)
                        .ConfigureAwait(false);
                }
                finally
                {
                    try { process.StandardInput.Close(); }
                    finally
                    {
                        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                    }
                }
                if (process.ExitCode != 0) throw new IOException("session.hostCommand");
            }
        }
    }
}
