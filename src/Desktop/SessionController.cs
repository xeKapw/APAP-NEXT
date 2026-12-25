using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using Apap.Windows;

namespace Apap.Desktop;

// Transitions run on the main dispatcher. A shell belongs to one backend for its
// entire lifetime, including outstanding WebView callbacks and the map overlay.
internal sealed class SessionController(string root, string content)
{
    public string Root => root;
    private readonly string _logSession = LogRetention.NewSession(DateTimeOffset.UtcNow);
    private static string T(string key) => Program.Text(key);
    private readonly Application _app = Application.Current;
    private Shell? _shell;
    private Workbench? _local;
    private IDisposable? _lease;
    private volatile SessionRpc? _remote;
    private volatile ChildHost? _host;
    private SessionPeer? _started;
    private int _childId;
    private Shell? _closingShell;
    private CancellationTokenSource? _transition;
    private bool _quitting;
    private bool _closeQueued;
    internal string EnvironmentInfo { get; set; } = "";
    private bool _lost;
    private string? _loss;
    private long _connectedAt;
    private string? _cleanup;
    private string? _connection;
    private readonly SemaphoreSlim _viewGate = new(1, 1);
    private enum Preview { ReadOnly, Reserved, Interactive }
    private Preview _preview;

    internal Task<GameVolume?> VolumeAsync(Shell shell, GameVolume? change, CancellationToken cancel)
    {
        if (shell != _shell || _remote == null || _host is not { } host || _transition != null)
            throw new DataError("session.disconnected");
        return host.VolumeAsync(change, cancel);
    }

    private async Task RecordAsync(string detail, bool failure)
    {
        if (_local != null) { _local.RecordSession(detail, failure); return; }
        // Final application exit, after the backend has flushed and released its lease.
        await Task.Run(() =>
        {
            using var ownership = SessionRpc.LockData(root);
            using var log = new RecentLog(Path.Combine(root, "records", "logs"), _logSession);
            log.Add("session.event", detail, failure);
        });
    }

    public void Start()
    {
        _lease = SessionRpc.LockData(root);
        _local = new Workbench(root, content, T, logSession: _logSession);
        OpenShell();
    }

    private void OpenShell()
    {
        var shell = _shell = new Shell(this, _local, _remote);
        _app.MainWindow = shell;
        shell.Closing += (_, e) =>
        {
            if (shell == _closingShell) { e.Cancel = true; return; }
            if (shell != _shell) return;
            e.Cancel = true;
            if (_transition != null || _closeQueued || _quitting) return;
            // Leave WPF's Closing callback before displaying a dialog or issuing the final Close.
            _closeQueued = true;
            _app.Dispatcher.InvokeAsync(() =>
            {
                _closeQueued = false;
                if (_shell == shell && _transition == null) _ = SwitchAsync(false, quit: true);
            });
        };
        shell.Closed += (_, _) =>
        {
            if (shell != _shell) return;
            _quitting = true;
            if (_transition != null) _transition.Cancel();
            else _ = SwitchAsync(false);
        };
        shell.Show();
        shell.StartBackground();
    }

    public void Fault(Exception error)
    {
        Pause();
        _shell?.ShowProblem(T("app.error") + " · " + error.GetType().Name);
    }

    public void Pause()
    {
        _shell?.InvalidatePendingControl();
        _local?.Pause();
        if (_remote != null) _ = PauseAsync(_remote);
    }

    private async Task PauseAsync(SessionRpc remote)
    {
        try { await remote.Ask("pause"); }
        catch (Exception) { Lost(remote); }
    }

    public void Stop()
    {
        _local?.Stop();
        _remote?.StopButton();
    }

    internal async Task WaitForView(CancellationToken token)
    {
        await _viewGate.WaitAsync(token);
        try
        {
            if (_preview == Preview.Reserved && _host is { } host && _remote is { } worker)
                await RollbackPreview(host, worker);
        }
        finally { _viewGate.Release(); }
    }

    // A failed hide must keep the worker blocked. Retry before the next view or start.
    private async Task RollbackPreview(ChildHost host, SessionRpc worker)
    {
        if (_preview != Preview.ReadOnly) _preview = Preview.Reserved;
        await host.ViewAsync(0, 0, 0, 0, 0, 0, false, CancellationToken.None);
        if (_preview == Preview.ReadOnly) return;
        await worker.Ask("preview", false);
        _preview = Preview.ReadOnly;
    }

    public async Task LaunchAsync(int? epoch)
    {
        if (_remote is not { } worker) throw new DataError("session.disconnected");
        string problem = await worker.Ask("launchGame", epoch.HasValue, originalEpoch: epoch);
        if (problem.Length != 0) throw new DataError(problem);
    }

    private static async Task LogPreview(SessionRpc worker, string detail, bool failure)
    {
        try { await worker.Ask("sessionLog", new { detail, failure }); }
        catch (Exception ex) { Trace.TraceWarning("Preview log unavailable: {0}", ex.GetType().Name); }
    }

    private CancellationTokenSource? _placing;
    private int _viewGeneration;

    public async Task ViewAsync(Shell shell, nint parent, int x, int y, int width, int height, bool interactive)
    {
        if (shell == _shell && (width <= 0 || height <= 0))
        {
            _viewGeneration++;
            _placing?.Cancel();
        }
        int generation = _viewGeneration;
        await _viewGate.WaitAsync();
        try
        {
            if (shell != _shell || _remote is not { } worker || _host is not { } host)
                throw new DataError("session.disconnected");
            if (generation != _viewGeneration) return;
            interactive &= width > 0 && height > 0;
            // Reserve before enabling input; release only after the viewer is read-only or gone.
            if (_preview == Preview.Reserved) await RollbackPreview(host, worker);
            if (generation != _viewGeneration) return;
            using var placement = _placing = new CancellationTokenSource();
            try
            {
                bool entering = interactive && _preview == Preview.ReadOnly;
                if (entering)
                {
                    _preview = Preview.Reserved;
                    await worker.Ask("preview", true);
                }
                await host.ViewAsync(parent, shell.BrowserHandle, x, y, width, height, interactive, placement.Token,
                    (detail, failed) => _ = LogPreview(worker, detail, failed));
                if (entering)
                {
                    await worker.Ask("previewReady").WaitAsync(placement.Token);
                    _preview = Preview.Interactive;
                }
                else if (!interactive && _preview == Preview.Interactive)
                {
                    await worker.Ask("preview", false);
                    _preview = Preview.ReadOnly;
                }
            }
            catch
            {
                await RollbackPreview(host, worker);
                throw;
            }
            finally { _placing = null; }
        }
        finally { _viewGate.Release(); }
    }

    public void RequestSwitch(Shell shell)
    {
        if (shell == _shell && !_quitting && !_closeQueued) _ = SwitchAsync(_remote == null);
    }

    public void Lost(object source, string reason = "Worker.IO", SessionRpc? stopped = null)
    {
        if (source != _remote && source != _host) return;
        _loss ??= reason;
        _lost = true;
        if (stopped != _remote) _remote?.InterruptSession(false);
        if (_transition != null) _transition.Cancel();
        else _ = SwitchAsync(false);
    }

    private async Task ConnectWorker(SessionStartup startup, CancellationToken token)
    {
        var host = _host = new ChildHost();
        host.Lost += reason =>
        {
            var link = _remote;
            if (host == _host) link?.InterruptSession(false);
            _app.Dispatcher.InvokeAsync(() => Lost(host, reason, link));
        };
        int sid = _childId = await host.ConnectAsync(startup, token);
        startup.Advance(StartupStage.Worker);
        var link = _remote = await SessionRpc.ConnectAsync(sid, root, async (args, cancel) =>
        {
            int pid = await host.LaunchAsync(sid, Environment.ProcessPath!, args, true, cancel);
            _started = new SessionPeer(pid);
            startup.Advance(StartupStage.Handshake);
            return _started;
        }, token, _logSession);
        link.Lost += reason => _app.Dispatcher.InvokeAsync(() => Lost(link, "Worker." + reason));
        token.ThrowIfCancellationRequested();
    }

    private async Task CloseWorker(WorkbenchDialog progress, bool unconfirmed = false)
    {
        var clock = Stopwatch.StartNew();
        progress.BeginCleanup();
        var status = progress.Description;
        status.Text = T("session.waitWorker");
        var worker = _remote;
        _remote = null;
        if (worker != null)
        {
            try { await worker.DisposeAsync(); }
            catch (Exception error)
            {
                _cleanup = $"Worker=0x{error.HResult:X8}";
                Trace.TraceError("Worker exit: {0}", error);
            }
        }
        // Also cover a failed handshake and a worker still flushing logs. Keep the
        // original process handle until positive confirmation, never just a PID.
        if (worker == null && _started != null && !_started.HasExited)
        {
            status.Text = T("session.waitWorker");
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try { await _started.WaitForExitAsync(wait.Token); }
            catch (OperationCanceledException) when (wait.IsCancellationRequested)
            {
                Trace.TraceWarning("Worker still exiting; verify its handle after child logoff.");
            }
        }
        long workerMs = clock.ElapsedMilliseconds;
        var host = _host;
        _host = null;
        status.Text = T("session.closing");
        try { if (host != null) await host.DisconnectAsync(); }
        catch (Exception error)
        {
            // Logoff may outlast the host command. Verify through Windows independently.
            _cleanup = $"{_cleanup} {ChildHost.CleanupCode(error)}".TrimStart();
            Trace.TraceError("Child logoff: {0}", error);
        }
        long hostMs = clock.ElapsedMilliseconds;
        // Both unknown-ID confirmation and logoff retries require the host to have exited.
        if (host != null) await WaitForHost(host, progress, clock);
        long retiredMs = clock.ElapsedMilliseconds;
        int sid = _childId;
        bool verify = sid > 0 || unconfirmed;
        if (verify)
        {
            progress.ResetRetry("session.retryLogoff");
            status.Text = T("session.closing");
            bool automaticSent = false;
            LogoffResult? retry = null;
            SessionEnvironmentItem? stale = null;
            long nextSlotCheck = 5000;
            int clear = 0;
            while (true)
            {
                bool gone = false;
                try
                {
                    gone = (_started == null || _started.HasExited) &&
                        await Task.Run(() => SessionExit.Confirmed(_childId, unconfirmed));
                }
                catch (Exception error) { Trace.TraceError("Session exit check: {0}", error); }
                clear = gone ? clear + 1 : 0;
                if (clear == 2) break;
                if (!gone && unconfirmed && clock.ElapsedMilliseconds >= nextSlotCheck)
                {
                    nextSlotCheck = clock.ElapsedMilliseconds + 5000;
                    var slot = await Task.Run(() => SessionExit.SlotProblem());
                    stale = slot?.Reason == "session.staleSlot" ? slot : null;
                }
                bool explain = clock.Elapsed >= TimeSpan.FromMinutes(1) || unconfirmed || _cleanup != null;
                if (!gone && _childId > 0)
                {
                    bool manual = explain && progress.RetryRequested();
                    if (manual || !automaticSent)
                    {
                        try
                        {
                            retry = await Task.Run(() => SessionExit.RetryLogoff(_childId, automatic: !manual));
                            automaticSent |= retry is LogoffResult.Sent or LogoffResult.Rejected;
                        }
                        catch (Exception ex)
                        {
                            automaticSent = true;
                            retry = LogoffResult.UnknownSession;
                            Trace.TraceError("Child logoff retry: {0}", ex);
                        }
                    }
                }
                if (!gone && (explain || retry is LogoffResult.MissingLogon or LogoffResult.ReusedId))
                {
                    string key = retry is LogoffResult.Sent or LogoffResult.Occupied ? "session.retry" : "session.retryDenied";
                    status.Text = _childId <= 0 ? T("session.unknownExit") : $"SID={_childId} · {retry} · {T(key)}";
                    if (unconfirmed && _childId > 0) status.Text += "\n" + T("session.unknownExit");
                    if (stale != null) status.Text = $"{stale.Detail}\n{T("session.staleSlot")}";
                }
                await Task.Delay(500);
            }
            // An unrelated or stale slot must block a new connect, not trap an already verified logoff.
            if (!unconfirmed && await Task.Run(() => SessionExit.SlotProblem()) is { } remaining)
                _cleanup = $"{_cleanup} {remaining.Reason} {remaining.Detail}".TrimStart();
            _childId = 0;
        }
        if (_started is { HasExited: true, ExitCode: not 0 })
            _cleanup = $"{_cleanup} WorkerExit=0x{_started.ExitCode:X8}".TrimStart();
        _exitTiming = $"workerWait={workerMs}ms hostClose={hostMs - workerMs}ms hostWait={retiredMs - hostMs}ms confirm={clock.ElapsedMilliseconds - retiredMs}ms " +
            $"worker={(_started == null ? "none" : "exited")} host={(host == null ? "none" : "exited")} SID={sid} wts={(verify ? "absent" : "n/a")} slotAfter={SessionExit.SlotId()}";
        _started?.Dispose();
        _started = null;
    }

    private async Task WaitForHost(ChildHost host, WorkbenchDialog progress, Stopwatch clock)
    {
        var status = progress.Description;
        progress.ResetRetry("exit.endHost");
        status.Text = T("exit.waitHost");
        string waiting = T("exit.hostSlow");
        while (!host.HostExited.IsCompleted)
        {
            if (clock.Elapsed >= TimeSpan.FromMinutes(1))
            {
                status.Text = waiting;
                if (progress.RetryRequested())
                {
                    try { host.EndRetiredHost(); }
                    catch (Exception ex)
                    {
                        _cleanup = $"{_cleanup} HostStop=0x{ex.HResult:X8}".TrimStart();
                        waiting = T("exit.hostStopFailed");
                    }
                }
            }
            await Task.WhenAny(host.HostExited, Task.Delay(500));
        }
        try { await host.HostExited; }
        catch (Exception error)
        {
            string code = ChildHost.CleanupCode(error);
            if (_cleanup?.Contains(code, StringComparison.Ordinal) != true)
                _cleanup = $"{_cleanup} {code}".TrimStart();
        }
    }

    private string? _exitTiming;
    private static readonly TimeSpan LocalGrace = TimeSpan.FromSeconds(15);

    private async Task QuitLocal(Shell shell, Workbench local)
    {
        _quitting = true;
        _shell = null;
        _closingShell = shell;
        WorkbenchDialog? progress = null;
        try
        {
            // Losing a window handle must not skip draining the backend or releasing its lease.
            if (shell.IsVisible)
            {
                try
                {
                    progress = WorkbenchDialog.Exiting(shell);
                    progress.Closing += (_, e) => e.Cancel = _closingShell != null;
                    progress.Show();
                }
                catch (Exception error)
                {
                    progress = null;
                    local.RecordSession($"exit.progress {RecentLog.ExceptionDetail(error)}", true);
                }
            }
            await FinishLocal(shell, local, progress);
        }
        catch (Exception error)
        {
            string detail = RecentLog.ExceptionDetail(error);
            try { await RecordAsync($"exit.failed {detail}", true); }
            catch (Exception ex) { Trace.TraceError("Exit log: {0}", ex); }
            try { WorkbenchDialog.Notify(null, "exit.failed", T("exit.check") + "\n" + detail); }
            catch (Exception ex) { Trace.TraceError("Exit notification: {0}", ex); }
        }
        finally
        {
            _closingShell = null;
            // Closing the owner also closes its progress window.
            try { if (shell.IsVisible) shell.Close(); }
            catch (Win32Exception ex) { Trace.TraceError("Exit window: {0}", ex); }
            finally { _app.Shutdown(); }
        }
    }

    private async Task FinishLocal(Shell shell, Workbench local, WorkbenchDialog? progress)
    {
        // One budget across commands, task shutdown and persistence. A timeout must
        // never let another backend open the same files while a writer is alive.
        var elapsed = Stopwatch.StartNew();
        bool fallback = false;
        using var timer = new CancellationTokenSource();
        var grace = Task.Delay(LocalGrace, timer.Token);
        void Status(string stage)
        {
            if (progress is not { IsVisible: true }) return;
            try { progress.Description.Text = (fallback ? T("exit.slow") + "\n" : "") + T(stage); }
            catch (Win32Exception error) { Trace.TraceError("Exit progress: {0}", error); }
        }

        async Task Wait(Task work, string stage)
        {
            if (!fallback && await Task.WhenAny(work, grace) == grace && !work.IsCompleted)
            {
                fallback = true;
                Status(stage);
                local.RecordSession($"exit.timeout stage={stage} elapsed={elapsed.ElapsedMilliseconds}ms", true);
                try { local.ForceRelease(); }
                catch (Exception ex) { Trace.TraceError("Exit release: {0}", ex.GetType().Name); }
                try { shell.ForceDrain(); }
                catch (Exception ex) { Trace.TraceError("Exit drain: {0}", ex.GetType().Name); }
            }
            await work;
        }

        try
        {
            try
            {
                await Wait(shell.DrainAsync(), "exit.draining");
                local.RecordSession($"exit.drained elapsed={elapsed.ElapsedMilliseconds}ms");
            }
            catch (Exception error)
            {
                local.RecordSession($"exit.draining elapsed={elapsed.ElapsedMilliseconds}ms {RecentLog.ExceptionDetail(error)}", true);
                throw;
            }
            finally
            {
                if (_quitting) Status("exit.saving");
                await Wait(local.DisposeAsync().AsTask(), "exit.saving");
            }
        }
        finally
        {
            timer.Cancel();
            _local = null;
            _lease?.Dispose();
            _lease = null;
        }
    }

    private async Task SwitchAsync(bool connect, bool quit = false)
    {
        if (_transition != null || _shell == null) return;
        if ((quit || _quitting) && _local != null)
        {
            await QuitLocal(_shell, _local);
            return;
        }
        using var change = _transition = new CancellationTokenSource();
        string? pending = null;
        bool failure = false;
        var old = _shell;
        var progress = WorkbenchDialog.Switching(connect);
        var status = progress.Description;
        progress.Closing += (_, e) =>
        {
            if (_transition != change) return;
            e.Cancel = true;
            if (!connect || change.IsCancellationRequested || !progress.CancelAction.IsVisible) return;
            progress.CancelAction.IsEnabled = false;
            status.Text = T("session.cancelling");
            change.Cancel();
        };
        try
        {
            if (!_lost && !_quitting)
            {
                if (!connect && !WorkbenchDialog.Confirm(old, quit ? "session.quitTitle" : "session.disconnect",
                    T(quit ? "session.quit" : "session.end"), quit ? "session.quitAction" : "session.endAction")) return;
                old.BlockSessionInput(true);
                if (connect)
                {
                    try
                    {
                        await old.WaitForIdle(0, change.Token);
                        var paths = _local!.SessionPaths;
                        if (!GameDevice.IsClientPath(paths.Game) || !GameDevice.IsClientPath(paths.Launcher) ||
                            paths.Game.Equals(paths.Launcher, StringComparison.OrdinalIgnoreCase)) throw new DataError("settings.exe");
                        string prompt = $"{T("session.closeClients")}\n\n{T("settings.path")}\n{paths.Game}\n\n{T("settings.launcherPath")}\n{paths.Launcher}";
                        if (!WorkbenchDialog.Confirm(old, "session.connect", prompt, "session.confirmConnect")) return;
                        await old.WaitForIdle(0, change.Token);
                        if (paths != _local.SessionPaths) throw new DataError("session.guard.busy");
                        status.Text = T("session.closingClients");
                        progress.CancelAction.IsEnabled = false;
                        progress.Show();
                        if (await Task.Run(() => SessionExit.SlotProblem(change.Token), change.Token) is { } slot)
                            throw new DataError(slot.Reason!) { Data = { ["client"] = slot.Detail } };
                        await Task.Run(() => GameDevice.CloseSessionClients(paths.Game, paths.Launcher), change.Token);
                        await old.WaitForIdle(0, change.Token);
                        if (paths != _local.SessionPaths) throw new DataError("session.guard.busy");
                        progress.CancelAction.IsEnabled = true;
                        status.Text = T("session.opening");
                    }
                    catch (DataError error)
                    {
                        failure = true;
                        pending = $"{T("session.check")} sessionSwitch | {EnvironmentInfo} | {error.Key}: {T(error.Key)}";
                        if (error.Data["client"] is string detail) pending += $" | {detail}";
                        throw;
                    }
                }
                else
                {
                    _quitting |= quit;
                    _remote!.InterruptSession(true);
                }
            }
            if (!connect && _connectedAt != 0)
            {
                long duration = Environment.TickCount64 - _connectedAt;
                failure = _lost;
                pending = $"{T(_lost ? "session.lost" : "session.ended")} | {_loss ?? "User"} | {duration} ms | pingMax={_remote?.HeartbeatMaxMs} ms | {_connection}";
                _connectedAt = 0;
                _connection = null;
            }
            if ((_quitting || _childId > 0) && old.IsVisible)
            {
                _closingShell = old;
                progress.Owner = old;
                progress.ShowInTaskbar = false;
                progress.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                if (_quitting) progress.Title = progress.Heading.Text = T("exit.title");
            }
            _shell = null;
            if (!progress.IsVisible && (!_quitting || _closingShell != null)) progress.Show();
            if (_local == null) old.BeginSessionExit();
            if (_host is { } host)
            {
                _viewGeneration++;
                _placing?.Cancel();
                await _viewGate.WaitAsync();
                try { await host.ViewAsync(0, 0, 0, 0, 0, 0, false, CancellationToken.None); }
                catch (Exception ex)
                {
                    // Never destroy a parent HWND with the live RDP control still attached.
                    Trace.TraceError("Detach viewer: {0}", ex);
                    await CloseWorker(progress);
                }
                finally { _preview = Preview.ReadOnly; _viewGate.Release(); }
            }
            if (_childId > 0) await CloseWorker(progress);
            if (_local is { } local) await FinishLocal(old, local, progress);
            else await old.DrainAsync();
            if (!_quitting && old.IsVisible)
            {
                _closingShell = null;
                progress.Owner = null;
                old.Close();
            }
            if (connect && !_quitting)
            {
                var previousExit = _exitTiming;
                _exitTiming = null;
                using var attempt = new StartupReport(EnvironmentInfo, status, change.Token);
                try
                {
                    await ConnectWorker(attempt.Startup, change.Token);
                    attempt.Startup.Advance(StartupStage.Game);
                    DataError? game = null;
                    try { await LaunchAsync(epoch: null); }
                    catch (DataError error) { game = error; }
                    change.Token.ThrowIfCancellationRequested();
                    attempt.Complete(game);
                    if (game != null) attempt.Show(progress);
                    change.Token.ThrowIfCancellationRequested();
                    await _remote!.Ask("sessionLog", new { detail = attempt.Detail, failure = game != null });
                    change.Token.ThrowIfCancellationRequested();
                    _connection = attempt.Detail;
                    _connectedAt = Environment.TickCount64;
                    OpenShell();
                    return;
                }
                catch (Exception error)
                {
                    _connection = null;
                    _connectedAt = 0;
                    string? loss = _loss;
                    if (loss == null && !change.IsCancellationRequested && attempt.Startup.Stage == StartupStage.Game &&
                        error is OperationCanceledException or TimeoutException or IOException) loss = "Worker.IO";
                    attempt.Complete(error, loss);
                    if (_childId == 0) _childId = attempt.Startup.OwnedSession;
                    try { await CloseWorker(progress, attempt.Startup.Unconfirmed); }
                    finally
                    {
                        bool cleanupFailed = _cleanup != null || attempt.Startup.Cleanup != null;
                        if (_cleanup != null) attempt.AppendCleanup(_cleanup);
                        attempt.AppendExit(previousExit, _exitTiming);
                        _cleanup = null;
                        pending = attempt.Detail;
                        failure = error is not OperationCanceledException || !change.IsCancellationRequested || _lost || cleanupFailed;
                        if (failure)
                            attempt.Show(progress);
                    }
                }
            }
            if (_host != null || _childId > 0) await CloseWorker(progress);
            if (_cleanup != null)
            {
                failure = true;
                pending += $" | {T("session.cleanupFailed")} {_cleanup}";
                _cleanup = null;
            }
            if (_lost && !_quitting && !connect) WorkbenchDialog.Notify(progress, "session.disconnected", T("session.lost"), pending);
            _lost = false;
            _loss = null;
            if (!_quitting) Start();
        }
        catch (Exception error)
        {
            failure = true;
            pending = $"{pending} sessionSwitch {RecentLog.ExceptionDetail(error)}".TrimStart();
            if (_closingShell != null && _childId > 0)
            {
                await CloseWorker(progress);
                _closingShell = null;
            }
            if (_shell == null) _quitting = true;
            if (!_lost || _quitting) Report(progress.IsVisible ? progress : old, error);
        }
        finally
        {
            if (pending != null)
            {
                if (_quitting && progress.IsVisible) status.Text = T("exit.logs");
                if (!connect && _exitTiming != null) pending += " | " + _exitTiming;
                try { await RecordAsync(pending, failure); }
                catch (Exception ex) { Trace.TraceError("Session exit log: {0}", ex.GetType().Name); }
            }
            _transition = null;
            progress.Close();
            if (_shell == old)
            {
                if (_quitting || _lost) _ = SwitchAsync(false);
                else
                {
                    try { old.BlockSessionInput(false); }
                    catch (Win32Exception error)
                    {
                        _local?.RecordSession($"session.restore {RecentLog.ExceptionDetail(error)}", true);
                        Report(old, error);
                    }
                }
            }
            else if (_quitting)
            {
                _closingShell = null;
                try { if (old.IsVisible) old.Close(); }
                finally { _app.Shutdown(); }
            }
        }
    }

    private static void Report(Window owner, Exception error)
    {
        string key = error is DataError problem ? problem.Key : error.Message.Split('\n')[0].Trim();
        WorkbenchDialog.Notify(owner, "session.failed", T(key) == key ? T("session.failed") + " · " + error.GetType().Name : T(key),
            error is Win32Exception ? RecentLog.ExceptionDetail(error) : null);
    }
}
