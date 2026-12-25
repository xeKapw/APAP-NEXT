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
    public static string CleanupCode(Exception error) => error is HostExit exit
        ? $"HostExit=0x{exit.Code:X8}" : $"Host=0x{error.HResult:X8}";
    sealed class HostExit(int code) : IOException("session.hostCommand") { public int Code => code; }

    internal static void RestoreStartup()
    {
        using var verified = new VerifiedHost();
        if (HostRunning()) throw new InvalidOperationException("session.busy");
        using var process = Process.Start(new ProcessStartInfo(HostPath, "--restore-startup")
        {
            WorkingDirectory = AppContext.BaseDirectory, UseShellExecute = false, CreateNoWindow = true
        }) ?? throw new IOException("session.hostStart");
        if (!process.WaitForExit(15000) || process.ExitCode != 0) throw new IOException("session.restoreFailed");
    }

    internal static bool HostRunning(int ownPid = 0)
    {
        var matches = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(HostName));
        try { return matches.Any(p => p.Id != ownPid && !p.HasExited); }
        finally { foreach (var p in matches) p.Dispose(); }
    }

    public async Task<int> ConnectAsync(SessionStartup startup, CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (current != null || !HostExited.IsCompleted) throw new InvalidOperationException("session.busy");
            var system = SessionEnvironment.CheckSystem();
            startup.Experimental = system.Experimental;
            if (!system.Ok) throw new InvalidOperationException(system.Reason);
            Trace.TraceInformation("Child session: {0}, experimental={1}", system.Detail, system.Experimental);
            var path = HostPath;
            using var verified = new VerifiedHost();
            token.ThrowIfCancellationRequested();
            if (HostRunning()) throw new InvalidOperationException("session.busy");
            using var parent = Process.GetCurrentProcess();
            var host = current = new Connection(path, reason => Lost?.Invoke(reason), startup, parent.SessionId);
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

                if (HostRunning(host.Pid)) throw new InvalidOperationException("session.busy");
                if (!SessionExit.BeforeConnect()) throw new IOException("session.checkFailed");
                startup.Advance(StartupStage.Guard);
                int sid = await MuMuGuard.DuringConnectAsync(async restoreViewer =>
                {
                    token.ThrowIfCancellationRequested();
                    async Task<int> ConnectDesktop()
                    {
                        token.ThrowIfCancellationRequested();
                        host.EnsureOnline();
                        startup.RecordSlot("slotBefore", SessionExit.SlotId());
                        // Interrupt the native wait but drain ownership events before returning cancellation.
                        startup.ConnectSent = true;
                        var result = await host.SendAsync(new
                        {
                            cmd = "connect", width = 1920, height = 1080, show_preview = false,
                            read_only = false, suppress_startup = true, logoff_on_exit = true,
                            existing_desktops = SessionExit.ExistingDesktops
                        }, CancellationToken.None, 150, token).ConfigureAwait(false);
                        int id = result.GetProperty("session_id").GetInt32();
                        if (!host.Remember(id) || result.GetProperty("state").GetString() != "connected")
                            throw new InvalidDataException(startup.HandoffSession > 0 ? "session.reconnectFailed" : "session.invalidId");
                        token.ThrowIfCancellationRequested();
                        return id;
                    }
                    try
                    {
                        int id = await ConnectDesktop().ConfigureAwait(false);
                        if (restoreViewer)
                        {
                            startup.HandoffSession = id;
                            await ViewerConsole.RestoreAsync(parent.SessionId, id, startup, async () =>
                            {
                                host.EnsureOnline();
                                SessionExit.Remember(id);
                                if (!SessionExit.Matches(id)) throw new IOException("session.detachFailed");
                                var state = await host.SendAsync(new { cmd = "detach_console", session_id = id },
                                    CancellationToken.None, 10).ConfigureAwait(false);
                                if (state.GetProperty("state").GetString() != "detached" || state.GetProperty("session_id").GetInt32() != id)
                                    throw new IOException("session.detachFailed");
                            }, ConnectDesktop, token).ConfigureAwait(false);
                        }
                        return id;
                    }
                    catch
                    {
                        try { await host.CloseAsync().ConfigureAwait(false); }
                        catch (Exception cleanup) { startup.Cleanup = CleanupCode(cleanup); }
                        throw;
                    }
                }, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (startup.HandoffSession > 0 && (startup.ReplacementSeen || !SessionExit.Matches(sid) || !ViewerConsole.Present(parent.SessionId) ||
                    !SessionEnvironment.WTSGetChildSessionId(out uint actual) || actual != sid || SessionExit.State(sid) != 0))
                    throw new IOException("session.reconnectFailed");
                host.SessionId = sid;
                host.EnsureOnline();
                startup.RecordSlot("slotConnected", SessionExit.SlotId());
                return sid;
            }
            catch
            {
                if (startup.ConnectSent) startup.RecordSlot("slotFailure", SessionExit.SlotId());
                try
                {
                    await host.CloseAsync().ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    startup.Cleanup = CleanupCode(error);
                    Trace.TraceError("Host cleanup: {0}", error);
                }
                finally { retiring = host; current = null; }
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

    // Called on the owner dispatcher. Keep its context across the gate wait.
    CancellationTokenSource? scalingCheck;
    public async Task ViewAsync(nint parent, nint browser, int x, int y, int width, int height, bool interactive,
        CancellationToken token, Action<string, bool>? report = null)
    {
        scalingCheck?.Cancel();
        await gate.WaitAsync(token);
        try
        {
            if (width <= 0 || height <= 0) { DetachView(); return; }
            token.ThrowIfCancellationRequested();
            var host = Online();
            if (view?.Parent != parent || view.Browser != browser) DetachView();
            string detail = "";
            try
            {
                bool verify = view == null || (interactive && !view.Interactive);
                view ??= new ChildView(parent, browser, (uint)host.Pid);
                view.Place(x, y, width, height, interactive);
                host.EnsureOnline();
                bool mismatch = !view.Fits(width, height, out detail);
                view.Reveal(interactive);
                if (mismatch) report?.Invoke($"preview.layout {detail}", false);
                if (verify) _ = VerifyScaling(host, detail, report);
            }
            catch (Exception ex)
            {
                string reason = ex.Message.StartsWith("session.", StringComparison.Ordinal) ? ex.Message : ex.GetType().Name;
                if (ex is not OperationCanceledException)
                    report?.Invoke($"preview.failed reason={reason} hr=0x{ex.HResult:X8} {detail}", true);
                DetachView();
                throw;
            }
        }
        finally { gate.Release(); }
    }

    // Serialize stdio with launch/shutdown, but never make input wait for a scaling reply.
    async Task VerifyScaling(Connection host, string detail, Action<string, bool>? report)
    {
        using var check = scalingCheck = new CancellationTokenSource();
        try
        {
            await gate.WaitAsync(check.Token);
            try
            {
                if (current != host) return;
                string result = await host.CheckScaling(check.Token);
                if (result.Length != 0) report?.Invoke($"preview.layout {detail} {result}", false);
            }
            finally { gate.Release(); }
        }
        catch (OperationCanceledException) when (check.IsCancellationRequested) { }
        catch (Exception ex) { report?.Invoke($"preview.layout {detail} smart={ex.GetType().Name}", false); }
        finally { if (scalingCheck == check) scalingCheck = null; }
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

    public async Task<GameVolume?> VolumeAsync(GameVolume? change, CancellationToken cancel)
    {
        await gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            var host = Online();
            return await Task.Run(() => host.Volume(change), cancel).ConfigureAwait(false);
        }
        catch (System.Runtime.InteropServices.COMException ex) { throw new Apap.Core.DataError("audio.failed", ex); }
        finally { gate.Release(); }
    }

    // DisconnectAsync leaves the original process handle available for supervised retirement.
    Connection? retiring;
    public Task HostExited => retiring?.Exited ?? Task.CompletedTask;
    public void EndRetiredHost() => retiring?.EndIfRunning();
    public Task DisconnectAsync() => CloseAsync(false);
    public async ValueTask DisposeAsync()
    {
        try { await CloseAsync(true).ConfigureAwait(false); }
        finally { await HostExited.ConfigureAwait(false); }
    }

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
                if (host != null)
                {
                    try { await host.CloseAsync().ConfigureAwait(false); }
                    finally { retiring = host; current = null; }
                }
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
        readonly SessionStartup startup;
        readonly int parent;
        readonly Task reader;
        int sequence, ended;
        Task? closing;
        public int Pid => process.Id;
        public GameVolume? Volume(GameVolume? change) => GameAudio.Volume(process, change);
        bool ConnectSent => startup.ConnectSent;
        public volatile int SessionId;

        public Connection(string path, Action<string> lost, SessionStartup startup, int parent)
        {
            this.startup = startup;
            this.parent = parent;
            this.lost = lost;
            var start = new ProcessStartInfo(path)
            {
                WorkingDirectory = Path.GetDirectoryName(path)!, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
                ArgumentList = { "--parent-pid", Environment.ProcessId.ToString() }
            };
            process = Process.Start(start) ?? throw new IOException("session.hostStart");
            reader = ReadAsync();
        }

        public bool Remember(int id)
        {
            if (!startup.Remember(id, parent)) return false;
            CaptureLogon();
            return true;
        }

        // Never learn a replacement login during UU reconnect or from an empty slot.
        void CaptureLogon()
        {
            if (SessionId == 0 && Volatile.Read(ref ended) == 0 && startup.Disconnect == null &&
                startup.HandoffSession == 0 && !startup.ReplacementSeen)
                SessionExit.Remember(startup.OwnedSession);
        }

        public void EnsureOnline()
        {
            if (Volatile.Read(ref ended) != 0) throw new IOException("session.disconnected");
        }

        void End()
        {
            if (Interlocked.Exchange(ref ended, 1) == 0 && SessionId > 0)
                _ = Task.Run(() => lost(startup.Disconnect ?? "Host.EOF"));
        }

        async Task ReadAsync()
        {
            try
            {
                while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
                {
                    var message = JsonSerializer.Deserialize<JsonElement>(line);
                    if (message.GetProperty("type").GetString() == "event")
                    {
                        if (message.GetProperty("event").GetString() == "state_changed" &&
                            message.GetProperty("state").GetString() is "connecting" or "connected" &&
                            message.TryGetProperty("session_id", out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetInt32(out int sid))
                            Remember(sid);
                        if (Volatile.Read(ref ended) == 0) startup.Observe(message);
                        if (startup.Stage is StartupStage.Logon or StartupStage.Desktop) CaptureLogon();
                    }
                    if (message.GetProperty("type").GetString() == "response")
                        replies.Writer.TryWrite(message);
                    else if (message.TryGetProperty("state", out var state) && state.GetString() == "disconnected")
                    {
                        Trace.TraceInformation("Child host disconnected");
                        End();
                    }
                    else if (message.TryGetProperty("level", out var level) && level.GetString() is "warning" or "error")
                    {
                        Trace.TraceWarning("Child host: {0}", level.GetString());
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

        void CancelConnect()
        {
            CaptureLogon();
            try { process.StandardInput.WriteLine("cancel_connect"); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { Trace.TraceWarning("Host cancellation: {0}", ex.HResult); }
        }

        // SmartSizing is advisory. A late reply is skipped by SendAsync's request id check.
        public async Task<string> CheckScaling(CancellationToken token)
        {
            string reason = "";
            for (int retry = 0; retry <= 1; retry++)
            {
                if (retry != 0) await Task.Delay(100, token).ConfigureAwait(false);
                EnsureOnline();
                try
                {
                    var state = await SendAsync(new { cmd = "ensure_scaling" }, token, 2).ConfigureAwait(false);
                    if (state.GetProperty("enabled").GetBoolean())
                        return retry == 0 ? "" : $"smart=recovered initial={reason}";
                    reason = $"0x{state.GetProperty("error").GetInt32():X8}";
                }
                catch (Exception ex) when (ex is TimeoutException or IOException or KeyNotFoundException or InvalidOperationException or FormatException)
                {
                    reason = $"{ex.GetType().Name}:0x{ex.HResult:X8}";
                }
            }
            return $"smart=unverified retries=1 error={reason}";
        }

        public async Task<JsonElement> SendAsync(object command, CancellationToken token, int seconds = 15,
            CancellationToken cancelConnect = default)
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
                using var interrupt = cancelConnect.Register(CancelConnect);
                while (true)
                {
                    var reply = await replies.Reader.ReadAsync(deadline.Token).ConfigureAwait(false);
                    // A timed-out command may still complete before its successor.
                    if (reply.GetProperty("id").GetInt32() != id) continue;
                    if (!reply.GetProperty("ok").GetBoolean())
                    {
                        cancelConnect.ThrowIfCancellationRequested();
                        if (request["cmd"]?.GetValue<string>() is "connect" or "launch" || !ConnectSent)
                            startup.Reject(reply);
                        Trace.TraceError("Child host failed: {0}", request["cmd"]);
                        throw new IOException("session.hostCommand");
                    }
                    return reply.TryGetProperty("data", out var data) ? data : default;
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && !cancelConnect.IsCancellationRequested)
            {
                throw new TimeoutException("session.hostTimeout");
            }
        }

        // A failed cleanup stays failed for subsequent Disconnect/Dispose calls. An exited
        // process alone cannot establish that the session and its worker were logged off.
        public Task CloseAsync() => closing ??= ShutdownAsync();
        public Task Exited { get; private set; } = Task.CompletedTask;

        // Only the process object returned by Start, never a PID lookup or process tree.
        public void EndIfRunning()
        {
            if (Exited.IsCompleted) return;
            if (!process.HasExited) process.Kill();
        }

        async Task FinishAsync()
        {
            using (process)
            {
                await process.WaitForExitAsync().ConfigureAwait(false);
                await reader.ConfigureAwait(false);
                if (process.ExitCode != 0) throw new HostExit(process.ExitCode);
            }
        }

        async Task ShutdownAsync()
        {
            try
            {
                CaptureLogon();
                Interlocked.Exchange(ref ended, 1);
                if (process.HasExited)
                {
                    if (ConnectSent) throw new IOException("session.disconnected");
                    return;
                }
                if (ConnectSent)
                {
                    await SendAsync(new { cmd = "disconnect", logoff = true }, CancellationToken.None, 20)
                        .ConfigureAwait(false);
                    if (SessionExit.SlotProblem() is { } slot) throw new IOException(slot.Reason);
                }
                await SendAsync(new { cmd = "shutdown", logoff = ConnectSent }, CancellationToken.None, 10)
                    .ConfigureAwait(false);
            }
            finally
            {
                try { process.StandardInput.Close(); }
                finally
                {
                    // Bound only the caller's wait. FinishAsync owns the original handle until exit.
                    Exited = FinishAsync();
                    await Exited.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                }
            }
        }
    }
}
