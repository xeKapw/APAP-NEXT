using System.Windows.Interop;
using Apap.Windows;

namespace Apap.Desktop;

internal sealed partial class Shell
{
    private int _pending;
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _background = Task.CompletedTask;

    internal void BeginSessionExit()
    {
        IsEnabled = false;
        _closing.Cancel();
    }

    private void Finished()
    {
        if (--_pending == 0 && _closing.IsCancellationRequested) _drained.TrySetResult();
    }

    internal async Task DrainAsync()
    {
        await _background;
        if (_pending != 0 && _workspace != null) await _drained.Task;
    }

    internal void StartBackground()
    {
        if (_remote == null)
        {
            _background = _workspace!.MaintainAsync(_closing.Token);
            return;
        }
        _background = WorkbenchStop.WatchAsync(new WindowInteropHelper(this).Handle, () =>
        {
            try { _remote.Emergency(); }
            catch (Exception) { Dispatcher.InvokeAsync(() => _controller.Lost(_remote)); }
        }, _closing.Token);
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
        bool write = command != "sessionCheck";
        if (_repairing || write && _workspace == null) throw new DataError("session.guard.busy");
        if (write) _repairing = true;
        try
        {
            if (write) await WaitForIdle(1, _closing.Token);
            return await Task.Run(() =>
            {
                var report = command switch
                {
                    "sessionRepair" => SessionEnvironment.Repair(_controller.Root),
                    "sessionRestore" => SessionEnvironment.Restore(_controller.Root),
                    _ => SessionEnvironment.Check(_controller.Root)
                };
                if (_workspace == null) return report with { CanRepair = false, CanRestore = false };
                bool client = _workspace.HasSessionClient;
                return report with { Ready = report.Ready && client, Items = [.. report.Items, new("client", client)] };
            }, _closing.Token);
        }
        finally { if (write) _repairing = false; }
    }

    private async Task<object> SessionCommand(string command, JsonElement body)
    {
        switch (command)
        {
            case "sessionCheck" or "sessionRepair" or "sessionRestore":
                return await EnvironmentReport(command);
            case "sessionSwitch":
                if (_workspace != null && !(await EnvironmentReport("sessionCheck")).Ready)
                    throw new DataError("session.environment");
                _closing.Token.ThrowIfCancellationRequested();
                _ = Dispatcher.InvokeAsync(() => _controller.RequestSwitch(this));
                return true;
            case "sessionLaunch":
                await _controller.LaunchAsync();
                return true;
            case "sessionView":
                int width = body.GetProperty("width").GetInt32(), height = body.GetProperty("height").GetInt32();
                if (width <= 0 || height <= 0) await HideView();
                else await _controller.ViewAsync(this, new WindowInteropHelper(this).Handle,
                    body.GetProperty("x").GetInt32(), body.GetProperty("y").GetInt32(), width, height,
                    body.GetProperty("interactive").GetBoolean());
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
