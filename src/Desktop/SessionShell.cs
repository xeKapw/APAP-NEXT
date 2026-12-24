using System.Windows.Interop;
using Apap.Windows;

namespace Apap.Desktop;

internal sealed partial class Shell
{
    private int _pending;
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _background = Task.CompletedTask;

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool EnableWindow(nint window, bool enabled);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(nint window);

    private bool _sessionBlocked;

    internal void BlockSessionInput(bool blocked)
    {
        if (_sessionBlocked == blocked) return;
        var window = new WindowInteropHelper(this).Handle;
        if (window == 0) return;
        _sessionBlocked = true;
        // EnableWindow reports the previous disabled state, not success.
        EnableWindow(window, !blocked);
        int error = System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
        if (IsWindowEnabled(window) == blocked)
        {
            _sessionBlocked = !blocked;
            throw new System.ComponentModel.Win32Exception(error == 0 ? 31 : error);
        }
        _sessionBlocked = blocked;
    }

    internal void BeginSessionExit()
    {
        if (_closing.IsCancellationRequested) return;
        try { BlockSessionInput(true); }
        catch (System.ComponentModel.Win32Exception error)
        {
            _workspace?.RecordSession($"exit.disable {Apap.Core.RecentLog.ExceptionDetail(error)}", true);
        }
        _workspace?.BeginShutdown();
        try { _closing.Cancel(); }
        catch (AggregateException error) { System.Diagnostics.Trace.TraceError("Cancel shell: {0}", error); }
        StopWeb();
    }

    internal void ForceDrain()
    {
        // The exit progress window can also be owned by this shell.
        foreach (var dialog in OwnedWindows.OfType<WorkbenchDialog>().Where(d => d.CancelAction.IsCancel).ToArray())
        {
            try { dialog.Close(); }
            catch (InvalidOperationException error) { System.Diagnostics.Trace.TraceError("Close prompt: {0}", error); }
        }
        DisposeWeb();
    }

    private void Finished()
    {
        if (--_pending == 0 && _closing.IsCancellationRequested) _drained.TrySetResult();
    }

    internal async Task DrainAsync()
    {
        // The controller detaches the embedded viewer before entering this phase.
        BeginSessionExit();
        try
        {
            await Task.WhenAll(_background, _publisher ?? Task.CompletedTask, _map?.PendingSave ?? Task.CompletedTask,
                _pending == 0 ? Task.CompletedTask : _drained.Task);
        }
        finally { DisposeWeb(); }
    }

    internal void StartBackground()
    {
        if (_remote == null)
        {
            _background = _workspace!.MaintainAsync(_closing.Token);
            return;
        }
        _background = WatchStop(_remote);
    }

    private async Task WatchStop(SessionRpc remote)
    {
        try
        {
            await WorkbenchStop.WatchAsync(new WindowInteropHelper(this).Handle, remote.Emergency, remote.MarkAnomaly, _closing.Token);
        }
        catch (Exception error)
        {
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (!_closing.IsCancellationRequested) _controller.Lost(remote, "WorkbenchStop." + error.GetType().Name);
            });
        }
    }

    private bool _repairing;

    internal async Task WaitForIdle(int ownCommands, CancellationToken token)
    {
        for (int i = 0; i < 40; i++)
        {
            token.ThrowIfCancellationRequested();
            if (PendingCommands == ownCommands && _workspace?.CanSwitch == true) return;
            await Task.Delay(75, token);
        }
        throw new DataError("session.guard.busy");
    }

    private async Task<SessionEnvironmentReport> EnvironmentReport(string command)
    {
        bool write = command is "sessionRepair" or "sessionRestore";
        if (_repairing || write && _workspace == null) throw new DataError("session.guard.busy");
        if (write) _repairing = true;
        try
        {
            if (write) await WaitForIdle(1, _closing.Token);
            var result = await Task.Run(() =>
            {
                var report = command switch
                {
                    "sessionRepair" => SessionEnvironment.Repair(_controller.Root),
                    "sessionRestore" => SessionEnvironment.Restore(_controller.Root),
                    _ => SessionEnvironment.Check(_controller.Root, connected: _remote != null)
                };
                if (_workspace == null) return report with { CanRepair = false, CanRestore = false };
                var (game, launcher) = _workspace.SessionPaths;
                bool same = game.Length > 0 && game.Equals(launcher, StringComparison.OrdinalIgnoreCase);
                return report with { Items = [.. report.Items, new("client", GameDevice.IsClientPath(game)),
                    new("launcher", !same && GameDevice.IsClientPath(launcher), Reason: same ? "settings.sameExe" : null)] };
            }, _closing.Token);
            if (command != "sessionCheck")
            {
                _controller.EnvironmentInfo = StartupReport.Describe(result);
                if (write || !result.Ready) _workspace?.RecordSession(StartupReport.Check(command, result), !result.Ready);
            }
            return result;
        }
        finally { if (write) _repairing = false; }
    }

    private async Task<object?> SessionCommand(string command, JsonElement body, int? epoch)
    {
        switch (command)
        {
            case "sessionPrograms":
                if (_workspace == null) throw new DataError("session.guard.busy");
                var programs = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
                System.IO.Directory.CreateDirectory(programs);
                using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(programs)
                    { UseShellExecute = true })) return true;
            case "sessionElevate":
                if (_workspace == null) throw new DataError("session.guard.busy");
                _repairing = true;
                try
                {
                    await WaitForIdle(1, _closing.Token);
                    bool consent = await Dispatcher.InvokeAsync(() => !_closing.IsCancellationRequested &&
                        WorkbenchDialog.Confirm(this, "session.elevate", T("session.restartHint"), "session.elevate"));
                    if (!consent) return false;
                    await WaitForIdle(1, _closing.Token);
                    if (!Elevation.Restart(_controller.Root))
                    {
                        _workspace.RecordSession(T("session.restartFailed"), true);
                        throw new DataError("session.restartFailed");
                    }
                    _workspace.RecordSession(T("session.elevate"));
                    Close();
                    return true;
                }
                finally { _repairing = false; }
            case "sessionCheck" or "sessionRestore":
                return await EnvironmentReport(command);
            case "sessionSwitch" or "sessionRepair":
                // Disconnect needs no local check. Repair already returns the post-change report.
                var result = _workspace == null && command == "sessionSwitch" ? null : await EnvironmentReport(command);
                if (result is { Ready: false }) return result;
                _closing.Token.ThrowIfCancellationRequested();
                _ = Dispatcher.InvokeAsync(() => _controller.RequestSwitch(this));
                return result is null ? true : result;
            case "sessionVolume":
                var change = body.TryGetProperty("level", out var level)
                    ? new GameVolume(level.GetInt32(), body.GetProperty("muted").GetBoolean()) : null;
                return await _controller.VolumeAsync(this, change, _closing.Token);
            case "sessionLaunch":
                await _controller.LaunchAsync(epoch);
                return true;
            case "sessionView":
                int width = body.GetProperty("width").GetInt32(), height = body.GetProperty("height").GetInt32();
                if (width <= 0 || height <= 0) await HideView();
                else
                {
                    // The native viewer is a sibling of the browser, in client pixels.
                    var origin = _web!.PointToScreen(default) - PointToScreen(default);
                    await _controller.ViewAsync(this, new WindowInteropHelper(this).Handle,
                        body.GetProperty("x").GetInt32() + (int)Math.Round(origin.X),
                        body.GetProperty("y").GetInt32() + (int)Math.Round(origin.Y), width, height,
                        body.GetProperty("interactive").GetBoolean());
                }
                return true;
            default: throw new DataError("error.command");
        }
    }

    internal nint BrowserHandle => _web?.Handle ?? 0;

    private Task HideView() => _controller.ViewAsync(this, new WindowInteropHelper(this).Handle, 0, 0, 0, 0, false);

    private async void ResetView()
    {
        if (_remote == null || _closing.IsCancellationRequested) return;
        try { await HideView(); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError("Reset viewer: {0}", ex); }
    }
}
