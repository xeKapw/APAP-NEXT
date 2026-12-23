using System.Runtime.InteropServices;

namespace Apap.Windows;

// Observe the edge even while another window owns focus. Switching back with F10
// held must not turn a key press in another application into a stop request.
public static class WorkbenchStop
{
    [DllImport("user32")] private static extern short GetAsyncKeyState(int vk);

    public static async Task WatchAsync(nint window, Action stop, CancellationToken cancel)
    {
        const int f10 = 0x79;
        bool held = GetAsyncKeyState(f10) < 0;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(12));
        try
        {
            while (await timer.WaitForNextTickAsync(cancel).ConfigureAwait(false))
            {
                bool down = GetAsyncKeyState(f10) < 0;
                if (down && !held && window != 0 && WindowTarget.GetForegroundWindow() == window && !cancel.IsCancellationRequested)
                    stop();
                held = down;
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
    }
}
