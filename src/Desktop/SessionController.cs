using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Apap.Windows;

namespace Apap.Desktop;

// Transitions run on the main dispatcher. A shell belongs to one backend for its
// entire lifetime, including outstanding WebView callbacks and the map overlay.
internal sealed class SessionController(string root, string content)
{
    public string Root => root;
    private static string T(string key) => Program.Text(key);
    private readonly Application _app = Application.Current;
    private Shell? _shell;
    private Workbench? _local;
    private IDisposable? _lease;
    private volatile SessionRpc? _remote;
    private volatile ChildHost? _host;
    private Process? _started;
    private int _childId;
    private Shell? _closingShell;
    private CancellationTokenSource? _transition;
    private bool _quitting;
    private bool _lost;
    private readonly SemaphoreSlim _viewGate = new(1, 1);
    private bool _reserved;

    public void Start()
    {
        _lease = SessionRpc.LockData(root);
        _local = new Workbench(root, content, T);
        OpenShell();
    }

    private void OpenShell()
    {
        var shell = _shell = new Shell(this, _local, _remote);
        _app.MainWindow = shell;
        shell.Closing += (_, e) =>
        {
            if (shell == _closingShell) { e.Cancel = true; return; }
            if (shell != _shell || _remote == null || _lost || _quitting) return;
            e.Cancel = true;
            if (_transition == null) _app.Dispatcher.InvokeAsync(() => RequestSwitch(shell, quit: true));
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
        _remote?.Emergency();
    }

    internal async Task WaitForView(CancellationToken token)
    {
        await _viewGate.WaitAsync(token);
        _viewGate.Release();
    }

    public async Task LaunchAsync()
    {
        if (_remote is not { } worker) throw new DataError("session.disconnected");
        string problem = await worker.Ask("launchGame");
        if (problem.Length != 0) throw new DataError(problem);
    }

    public async Task ViewAsync(Shell shell, nint parent, int x, int y, int width, int height, bool interactive)
    {
        await _viewGate.WaitAsync();
        try
        {
            if (shell != _shell || _remote is not { } worker || _host is not { } host)
                throw new DataError("session.disconnected");
            interactive &= width > 0 && height > 0;
            // Reserve before enabling input; release only after the viewer is read-only or gone.
            try
            {
                bool entering = interactive && !_reserved;
                if (entering) await worker.Ask("preview", true);
                await host.ViewAsync(parent, shell.BrowserHandle, x, y, width, height, interactive, CancellationToken.None);
                if (entering)
                {
                    await worker.Ask("previewReady");
                    _reserved = true;
                }
            }
            catch
            {
                await host.ViewAsync(parent, 0, 0, 0, 0, 0, false, CancellationToken.None);
                await worker.Ask("preview", false);
                _reserved = false;
                throw;
            }
            if (!interactive && _reserved)
            {
                await worker.Ask("preview", false);
                _reserved = false;
            }
        }
        finally { _viewGate.Release(); }
    }

    public void RequestSwitch(Shell shell, bool quit = false)
    {
        if (shell == _shell && !_quitting) _ = SwitchAsync(_remote == null, quit);
    }

    public void Lost(object source)
    {
        if (source != _remote && source != _host) return;
        _lost = true;
        _remote?.Emergency();
        if (_transition != null) _transition.Cancel();
        else _ = SwitchAsync(false);
    }

    private async Task ConnectWorker(CancellationToken token)
    {
        var host = _host = new ChildHost();
        host.Lost += _ =>
        {
            var link = _remote;
            if (host == _host) link?.Emergency();
            _app.Dispatcher.InvokeAsync(() => Lost(host));
        };
        int sid = _childId = await host.ConnectAsync(token);
        var link = _remote = await SessionRpc.ConnectAsync(sid, root, async (args, cancel) =>
        {
            int pid = await host.LaunchAsync(sid, Environment.ProcessPath!, args, true, cancel);
            _started = Process.GetProcessById(pid);
            _ = _started.SafeHandle;
            return pid;
        }, token);
        link.Lost += _ => _app.Dispatcher.InvokeAsync(() => Lost(link));
        await link.Ask("ping");
        token.ThrowIfCancellationRequested();
    }

    private async Task CloseWorker(TextBlock status)
    {
        var worker = _remote;
        _remote = null;
        if (worker != null)
        {
            try { await worker.DisposeAsync(); }
            catch (Exception error) { Trace.TraceError("Worker exit: {0}", error); }
        }
        // Also cover a failed handshake and a worker still flushing logs. Keep the
        // original process handle until positive confirmation, never just a PID.
        if (_started != null && !_started.HasExited)
        {
            status.Text = T("session.waitWorker");
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try { await _started.WaitForExitAsync(wait.Token); }
            catch (OperationCanceledException) when (wait.IsCancellationRequested)
            {
                Trace.TraceWarning("Worker still exiting; verify its handle after child logoff.");
            }
        }
        var host = _host;
        _host = null;
        status.Text = T("session.closing");
        try { if (host != null) await host.DisposeAsync(); }
        catch (Exception error) when (_childId > 0)
        {
            // Logoff may outlast the host command. Verify through Windows independently.
            Trace.TraceError("Child logoff: {0}", error);
        }
        if (_childId > 0)
        {
            var elapsed = Stopwatch.StartNew();
            int clear = 0;
            while (clear < 2)
            {
                bool gone = false;
                try { gone = (_started == null || _started.HasExited) && await Task.Run(() => SessionExit.Confirmed(_childId)); }
                catch (Exception error) { Trace.TraceError("Session exit check: {0}", error); }
                clear = gone ? clear + 1 : 0;
                if (clear == 2) break;
                if (elapsed.Elapsed >= TimeSpan.FromMinutes(1))
                {
                    status.Text = T("session.retry");
                }
                await Task.Delay(500);
            }
            _childId = 0;
        }
        _started?.Dispose();
        _started = null;
    }

    private async Task SwitchAsync(bool connect, bool quit = false)
    {
        if (_transition != null || _shell == null) return;
        using var change = _transition = new CancellationTokenSource();
        var old = _shell;
        var progress = WorkbenchDialog.Switching(connect);
        var status = progress.Description;
        progress.Closing += (_, e) =>
        {
            if (_transition != change) return;
            e.Cancel = true;
            if (!connect || change.IsCancellationRequested) return;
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
                old.IsEnabled = false;
                if (connect)
                {
                    await old.WaitForIdle(0, change.Token);
                    if (!_local!.HasSessionClient) throw new DataError("settings.exe");
                }
                else
                {
                    _quitting |= quit;
                    _remote!.Emergency();
                }
            }
            if (_childId > 0 && old.IsVisible)
            {
                _closingShell = old;
                old.BeginSessionExit();
                progress.Owner = old;
                progress.ShowInTaskbar = false;
                progress.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            _shell = null;
            if (!_quitting || _closingShell != null) progress.Show();
            if (_host is { } host)
            {
                await _viewGate.WaitAsync();
                try { await host.ViewAsync(0, 0, 0, 0, 0, 0, false, CancellationToken.None); }
                catch (Exception ex)
                {
                    // Never destroy a parent HWND with the live RDP control still attached.
                    Trace.TraceError("Detach viewer: {0}", ex);
                    await CloseWorker(status);
                }
                finally { _reserved = false; _viewGate.Release(); }
            }
            if (_closingShell != null)
            {
                if (_childId > 0) await CloseWorker(status);
                _closingShell = null;
                progress.Owner = null;
            }
            if (old.IsVisible) old.Close();
            await old.DrainAsync();
            if (_local != null)
            {
                await _local.DisposeAsync();
                _local = null;
                _lease!.Dispose();
                _lease = null;
            }
            if (connect && !_quitting)
            {
                try
                {
                    await ConnectWorker(change.Token);
                    try { await LaunchAsync(); }
                    catch (DataError error) { Report(progress, error); }
                    change.Token.ThrowIfCancellationRequested();
                    OpenShell();
                    return;
                }
                catch (Exception error) when (error is not OperationCanceledException || !change.IsCancellationRequested)
                {
                    try { await CloseWorker(status); }
                    finally { Report(progress, error); }
                }
                catch (OperationCanceledException) { }
            }
            if (_host != null || _childId > 0) await CloseWorker(status);
            if (_lost && !_quitting) WorkbenchDialog.Notify(progress, "session.disconnected", T("session.lost"));
            _lost = false;
            if (!_quitting) Start();
        }
        catch (Exception error)
        {
            if (_closingShell != null && _childId > 0)
            {
                await CloseWorker(status);
                _closingShell = null;
            }
            if (_shell == null) _quitting = true;
            if (!_lost || _quitting) Report(progress.IsVisible ? progress : old, error);
        }
        finally
        {
            _transition = null;
            progress.Close();
            if (_shell == old)
            {
                if (_quitting || _lost) _ = SwitchAsync(false);
                else old.IsEnabled = true;
            }
            else if (_quitting) _app.Shutdown();
        }
    }

    private static void Report(Window owner, Exception error)
    {
        string key = error is DataError problem ? problem.Key : error.Message.Split('\n')[0].Trim();
        WorkbenchDialog.Notify(owner, "session.failed", T(key) == key ? T("session.failed") + " · " + error.GetType().Name : T(key));
    }
}
