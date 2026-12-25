using System.Runtime.InteropServices;

namespace Apap.Windows;

public static class SessionExit
{
    // The child slot can disappear on detach. Bind retries to this logon, not just the reusable ID.
    static ChildLogon? owned;
    static Dictionary<int, long> previous = [];
    internal static int[] ExistingDesktops => [.. previous.Keys];

    // Unknown-ID cleanup must not wait for unrelated users who were already logged in.
    internal static bool BeforeConnect()
    {
        owned = null;
        previous = [];
        return ChildSlotEmpty() && Absent(null, compareDesktops: true, capture: true);
    }

    internal static bool TryChild(out uint id) => SessionEnvironment.WTSGetChildSessionId(out id) ||
        (Marshal.GetLastWin32Error() == 1168 && id == uint.MaxValue);

    internal static bool ChildSlotEmpty() => TryChild(out uint id) && id == uint.MaxValue;

    public static string SlotId() => !TryChild(out uint id) ? "unknown" : id == uint.MaxValue ? "empty" : id.ToString();

    // A retiring desktop can disappear between the two enumerations. Only WTS can free its slot.
    public static SessionEnvironmentItem? SlotProblem(CancellationToken token = default)
    {
        const int retries = 4, intervalMs = 500; // Two seconds of grace, only when a slot was observed.
        ChildSlot? previousSample = null;
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (!TryChild(out uint id)) return new("slot", false, Reason: "session.checkFailed");
            if (id == uint.MaxValue) return null;
            using var self = System.Diagnostics.Process.GetCurrentProcess();
            int parent = self.SessionId;
            if (id is 0 or > int.MaxValue || parent <= 0 || id == parent)
                return new("slot", false, $"SID={id}", Reason: "session.checkFailed");
            int sessions = WTSEnumerateSessionsW(0, 0, 1, out var rows, out int count)
                ? Count<SessionInfo>(rows, count, parent, (int)id) : -1;
            int processes = WTSEnumerateProcessesW(0, 0, 1, out rows, out count)
                ? Count<ProcessInfo>(rows, count, parent, (int)id) : -1;
            var sample = new ChildSlot(id, sessions, processes);
            string? reason = TryChild(out uint current) ? sample.Recheck(current, previousSample) : "session.checkFailed";
            if (reason == null && ChildSlotEmpty()) return null;
            if (reason == "session.checkFailed" || attempt >= retries)
                return new("slot", false, $"SID={id} sessions={sessions} processes={processes}", Reason: reason ?? "session.slotChanging");
            previousSample = current == id ? sample : null;
            token.WaitHandle.WaitOne(intervalMs);
        }
    }

    private static int Count<T>(nint rows, int count, int parent, int target) where T : struct
    {
        try
        {
            bool sawParent = false;
            int matches = 0, size = Marshal.SizeOf<T>();
            for (int i = 0; i < count; i++)
            {
                int id = Marshal.ReadInt32(rows, i * size);
                sawParent |= id == parent;
                if (id == target) matches++;
            }
            return sawParent ? matches : -1;
        }
        finally { WTSFreeMemory(rows); }
    }

    internal static void Remember(int id)
    {
        if (id <= 0 || owned != null || previous.ContainsKey(id)) return;
        if (!SessionEnvironment.WTSGetChildSessionId(out uint child) || child != id || Info(id) is not { Logon: > 0 } info)
            return;
        Interlocked.CompareExchange(ref owned, new(id, info.Logon), null);
    }

    internal static bool Matches(int id) => owned is { } original && original.Id == id && Info(id)?.Logon == original.Logon;

    public static LogoffResult RetryLogoff(int id, bool automatic)
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        if (owned is not { } original) return LogoffResult.MissingLogon;
        if (ChildHost.HostRunning()) return LogoffResult.HostRunning;
        if (!TryChild(out uint child)) return LogoffResult.UnknownSlot;
        if (Info(id) is not { } current) return LogoffResult.UnknownSession;
        if (original.Blocked(id, self.SessionId, child, current.State, current.Logon, automatic) is { } reason) return reason;
        return WTSLogoffSession(0, id, false) ? LogoffResult.Sent : LogoffResult.Rejected;
    }

    static SessionDetails? Info(int id)
    {
        const int wtsSessionInfo = 24;
        if (!WTSQuerySessionInformationW(0, id, wtsSessionInfo, out var data, out int size)) return null;
        try
        {
            if (size < Marshal.SizeOf<SessionDetails>()) return null;
            var info = Marshal.PtrToStructure<SessionDetails>(data);
            return info.Id == id ? info : null;
        }
        finally { WTSFreeMemory(data); }
    }

    internal static int State(int id)
    {
        if (!WTSEnumerateSessionsW(0, 0, 1, out var rows, out int count)) return -1;
        try
        {
            for (int i = 0; i < count; i++)
            {
                var row = Marshal.PtrToStructure<SessionInfo>(rows + i * Marshal.SizeOf<SessionInfo>());
                if (row.Id == id) return row.State;
            }
            return -1;
        }
        finally { WTSFreeMemory(rows); }
    }

    // A disconnected desktop can still be running. Require both the session and
    // all of its processes to disappear, regardless of launcher or game name.
    public static bool Confirmed(int sessionId, bool compareDesktops) =>
        (sessionId > 0 || compareDesktops) && (!compareDesktops || !ChildHost.HostRunning() && ChildSlotEmpty()) &&
        Absent(sessionId > 0 ? sessionId : null, compareDesktops);

    static bool Absent(int? sessionId, bool compareDesktops, bool capture = false)
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        if (self.SessionId <= 0 || sessionId == self.SessionId) return false;
        HashSet<int>? unchanged = compareDesktops ? [] : null;
        SessionDetails? replaced = null;
        if (!WTSEnumerateSessionsW(0, 0, 1, out var sessions, out int count)) return false;
        try
        {
            // A later login under the same numeric ID cannot own processes of the
            // expired login. Require the slot to be empty and recheck after enumeration.
            if (!compareDesktops && owned is { } original && sessionId == original.Id &&
                Info(original.Id) is { } replacement && replacement.Logon > original.Logon && ChildSlotEmpty())
            {
                replaced = replacement;
                sessionId = null;
            }
            if (!Absent<SessionInfo>(sessions, count, sessionId, self.SessionId, unchanged, capture)) return false;
        }
        finally { WTSFreeMemory(sessions); }
        if (!WTSEnumerateProcessesW(0, 0, 1, out var processes, out count)) return false;
        try
        {
            return Absent<ProcessInfo>(processes, count, sessionId, self.SessionId, unchanged) &&
                (replaced is not { } newer || ChildSlotEmpty() && Info(newer.Id)?.Logon == newer.Logon);
        }
        finally { WTSFreeMemory(processes); }
    }

    private static bool Absent<T>(nint rows, int count, int? target, int parent, HashSet<int>? unchanged, bool capture = false) where T : struct
    {
        bool sawParent = false;
        int size = Marshal.SizeOf<T>();
        for (int i = 0; i < count; i++)
        {
            int id = Marshal.ReadInt32(rows, i * size);
            if (id == target) return false;
            if (unchanged != null && id > 0 && id != parent)
            {
                if (typeof(T) == typeof(SessionInfo))
                {
                    if (Marshal.PtrToStructure<SessionInfo>(rows + i * size).State == 6) continue;
                    if (Info(id) is not { Logon: > 0 } current) return false;
                    if (capture) previous[id] = current.Logon;
                    if (previous.TryGetValue(id, out long logon) && current.Logon == logon) unchanged.Add(id);
                }
                if (!unchanged.Contains(id)) return false;
            }
            sawParent |= id == parent;
        }
        return sawParent;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SessionInfo { public int Id; public nint Station; public int State; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo { public int SessionId, Pid; public nint Name, Sid; }

    // WTSINFOW: skip byte/frame counters and fixed UTF-16 station, domain and user buffers.
    [StructLayout(LayoutKind.Explicit, Size = 216)]
    private struct SessionDetails
    {
        [FieldOffset(0)] public int State;
        [FieldOffset(4)] public int Id;
        [FieldOffset(200)] public long Logon;
    }

    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    static extern bool WTSQuerySessionInformationW(nint server, int sessionId, int infoClass, out nint data, out int bytes);
    [DllImport("wtsapi32.dll")]
    static extern bool WTSLogoffSession(nint server, int sessionId, bool wait);

    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    private static extern bool WTSEnumerateSessionsW(nint server, int reserved, int version, out nint rows, out int count);
    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    private static extern bool WTSEnumerateProcessesW(nint server, int reserved, int version, out nint rows, out int count);
    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(nint memory);
}
