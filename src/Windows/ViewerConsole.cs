using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Apap.Windows;

internal static class ViewerConsole
{
    [DllImport("kernel32.dll")]
    static extern uint WTSGetActiveConsoleSessionId();

    // Unknown or multiple servers do not establish ownership of the console.
    static int ServerSession(out int pid)
    {
        pid = 0;
        Process[] servers = [];
        try
        {
            servers = Process.GetProcessesByName("GameViewerServer");
            if (servers.Length == 0) return -1;
            if (servers.Length != 1 || servers[0].HasExited) return -2;
            pid = servers[0].Id;
            return servers[0].SessionId;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return -2; }
        finally { foreach (var server in servers) server.Dispose(); }
    }

    internal static int ServerPid(int parent) => parent > 0 && WTSGetActiveConsoleSessionId() == parent &&
        ServerSession(out int pid) == parent ? pid : 0;

    internal static bool Present(int parent) => ServerPid(parent) > 0;

    internal static async Task WaitForExitAsync(int parent, CancellationToken token)
    {
        for (int i = 0; i < 24; i++)
        {
            token.ThrowIfCancellationRequested();
            if (WTSGetActiveConsoleSessionId() != parent) throw new IOException("session.viewerBusy");
            if (ServerSession(out _) == -1) return;
            await Task.Delay(250, token).ConfigureAwait(false);
        }
        throw new IOException("session.viewerBusy");
    }

    internal static async Task RestoreAsync(int parent, int id, SessionStartup startup, Func<Task> detach,
        Func<Task<int>> reconnect, CancellationToken token)
    {
        const int active = 0, disconnected = 4;
        int state = -1;
        uint child = uint.MaxValue;
        void Sample() => startup.ConsoleSample(parent, id, child, state);
        async Task WaitAsync(Func<bool> ready, string error)
        {
            var elapsed = Stopwatch.StartNew();
            while (true)
            {
                token.ThrowIfCancellationRequested();
                state = SessionExit.State(id);
                if (!SessionExit.TryChild(out child) || child != uint.MaxValue && child != id || !SessionExit.Matches(id))
                {
                    startup.ReplacementSeen = true;
                    Sample();
                    throw new IOException(error);
                }
                if (WTSGetActiveConsoleSessionId() == parent && ready()) { Sample(); return; }
                if (elapsed.ElapsedMilliseconds >= 15000 || WTSGetActiveConsoleSessionId() != parent)
                {
                    Sample();
                    throw new IOException(error);
                }
                await Task.Delay(250, token).ConfigureAwait(false);
            }
        }

        startup.Advance(StartupStage.Detach);
        await Task.Delay(2000, token).ConfigureAwait(false);
        await WaitAsync(() => child == id && state == active, "session.detachFailed").ConfigureAwait(false);
        await detach().ConfigureAwait(false);
        // The RDP event alone is not proof that Windows released the desktop.
        await WaitAsync(() => state == disconnected, "session.detachFailed").ConfigureAwait(false);
        startup.Advance(StartupStage.RestoreViewer);
        try { SessionEnvironment.RestoreViewer(); }
        catch (Exception ex) { throw new IOException("session.viewerFailed", ex); }
        int seen = 0;
        await WaitAsync(() => (seen = state == disconnected && Present(parent) ? seen + 1 : 0) >= 7,
            "session.viewerFailed").ConfigureAwait(false);

        startup.Advance(StartupStage.Reconnect);
        if (await reconnect().ConfigureAwait(false) != id) throw new IOException("session.reconnectFailed");
        startup.Advance(StartupStage.VerifyViewer);
        await Task.Delay(1500, token).ConfigureAwait(false);
        var handoff = new ConsoleHandoff(id);
        await WaitAsync(() => handoff.Stable(child, state, Present(parent)), "session.reconnectFailed").ConfigureAwait(false);
    }
}
