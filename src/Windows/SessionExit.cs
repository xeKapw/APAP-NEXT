using System.Runtime.InteropServices;

namespace Apap.Windows;

public static class SessionExit
{
    // A disconnected desktop can still be running. Require both the session and
    // all of its processes to disappear, regardless of launcher or game name.
    public static bool Confirmed(int sessionId)
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        if (sessionId <= 0 || sessionId == self.SessionId) return false;
        if (!WTSEnumerateSessionsW(0, 0, 1, out var sessions, out int count)) return false;
        try
        {
            if (!Absent<SessionInfo>(sessions, count, sessionId, self.SessionId)) return false;
        }
        finally { WTSFreeMemory(sessions); }
        if (!WTSEnumerateProcessesW(0, 0, 1, out var processes, out count)) return false;
        try { return Absent<ProcessInfo>(processes, count, sessionId, self.SessionId); }
        finally { WTSFreeMemory(processes); }
    }

    private static bool Absent<T>(nint rows, int count, int target, int parent) where T : struct
    {
        bool sawParent = false;
        int size = Marshal.SizeOf<T>();
        for (int i = 0; i < count; i++)
        {
            int id = Marshal.ReadInt32(rows, i * size);
            if (id == target) return false;
            sawParent |= id == parent;
        }
        return sawParent;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SessionInfo { public int Id; public nint Station; public int State; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo { public int SessionId, Pid; public nint Name, Sid; }

    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    private static extern bool WTSEnumerateSessionsW(nint server, int reserved, int version, out nint rows, out int count);
    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    private static extern bool WTSEnumerateProcessesW(nint server, int reserved, int version, out nint rows, out int count);
    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(nint memory);
}
