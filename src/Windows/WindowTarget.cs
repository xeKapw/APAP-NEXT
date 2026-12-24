using System.Diagnostics;
using System.Runtime.InteropServices;
using Apap.Core;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace Apap.Windows;

/// <summary>Physical client rectangle. Screen coordinates may be negative on secondary monitors.</summary>
internal readonly record struct Client(
    nint Handle, uint ProcessId, int X, int Y, int Width, int Height, uint Dpi, nint Monitor)
{
    public bool Foreground => WindowTarget.GetForegroundWindow() == Handle;

    public bool Matches(Client next) =>
        Handle == next.Handle && ProcessId == next.ProcessId &&
        Width == next.Width && Height == next.Height && Dpi == next.Dpi && Monitor == next.Monitor;

    public Pixel Clamp(Pixel p) => new(Math.Clamp(p.X, 0, Width - 1), Math.Clamp(p.Y, 0, Height - 1));

    public bool Exposed()
    {
        // Desktop duplication has no information about which HWND contributed each pixel.
        // Leave occluded windows to window-specific channels.
        int dx = Math.Max(0, Width / 2 - 3);
        int dy = Math.Max(0, Height / 2 - 3);
        for (int i = -1; i <= 1; i++)
            for (int j = -1; j <= 1; j++)
            {
                var point = new WindowTarget.Point(X + Width / 2 + dx * i, Y + Height / 2 + dy * j);
                if (WindowTarget.RootAt(point) != Handle) return false;
            }
        return true;
    }
}

internal static class WindowTarget
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Point(int x, int y)
    {
        public int X = x;
        public int Y = y;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    internal readonly struct PhysicalPixels : IDisposable
    {
        private readonly nint _previous;
        public PhysicalPixels() => _previous = SetThreadDpiAwarenessContext(-4); // Per monitor v2
        public void Dispose()
        {
            if (_previous != 0) SetThreadDpiAwarenessContext(_previous);
        }
    }

    public static IReadOnlyList<WindowInfo> List()
    {
        using var dpi = new PhysicalPixels();
        var windows = new List<WindowInfo>();
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || IsCloaked(window) || !GetClientRect(window, out var rect))
                return true;

            if (GetWindowThreadProcessId(window, out uint pid) == 0 || pid == Environment.ProcessId) return true;
            string name = ProcessName(pid);
            if (name.Length == 0) return true;
            var text = new char[512];
            int size = GetWindowTextW(window, text, text.Length);
            windows.Add(new(window, new string(text, 0, size), name, rect.Right, rect.Bottom));
            return true;
        }, 0);
        return windows;
    }

    public static string NormalizeProcessName(string? name)
    {
        string process = name?.Trim() ?? "";
        return process.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? process[..^4] : process;
    }

    public static nint Find(DeviceOptions options)
    {
        string process = NormalizeProcessName(options.ProcessName);
        nint requested = (nint)options.WindowId;
        if (requested != 0)
        {
            if (GetWindowThreadProcessId(requested, out uint pid) != 0 && pid != Environment.ProcessId &&
                IsWindowVisible(requested) &&
                (process.Length == 0 || string.Equals(ProcessName(pid), process, StringComparison.OrdinalIgnoreCase)))
                return requested;
        }
        if (process.Length == 0) return 0;
        return (nint)(List()
            .Where(w => string.Equals(w.ProcessName, process, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(w => (long)w.Width * w.Height)
            .FirstOrDefault()?.WindowId ?? 0);
    }

    private static string ProcessName(uint pid)
    {
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return "";
        }
    }

    public static bool TryMeasure(nint handle, out Client client)
    {
        client = default;
        if (handle == 0 || !IsWindowVisible(handle)) return false;
        if (GetWindowThreadProcessId(handle, out uint pid) == 0 || pid == Environment.ProcessId) return false;
        if (IsIconic(handle) || IsCloaked(handle))
        {
            client = new(handle, pid, 0, 0, 0, 0, 0, 0);
            return true;
        }
        Point p = default;
        if (!GetClientRect(handle, out var bounds) || !ClientToScreen(handle, ref p)) return false;
        client = new(handle, pid, p.X, p.Y, bounds.Right, bounds.Bottom,
            GetDpiForWindow(handle), MonitorFromWindow(handle, 2 /* nearest */));
        return true;
    }

    public static Pixel WindowInset(Client client, int width, int height)
    {
        if (width == client.Width && height == client.Height) return default;
        if (DwmGetWindowAttribute(client.Handle, 9 /* extended frame */, out Rect rect, 16) != 0 ||
            rect.Right - rect.Left != width || rect.Bottom - rect.Top != height)
        {
            if (!GetWindowRect(client.Handle, out rect)) throw new InvalidOperationException();
        }
        return new(client.X - rect.Left, client.Y - rect.Top);
    }

    public static bool TryFocus(DeviceOptions options)
    {
        nint handle = Find(options);
        if (handle == 0) return false;
        if (IsIconic(handle)) ShowWindow(handle, 9 /* SW_RESTORE */);
        if (GetWindowThreadProcessId(handle, out uint pid) != 0)
            AllowSetForegroundWindow(pid);
        BringWindowToTop(handle);
        if (SetForegroundWindow(handle)) return true;

        nint fg = GetForegroundWindow();
        if (fg == handle) return true;
        uint curThread = GetCurrentThreadId();
        uint fgThread = fg != 0 ? GetWindowThreadProcessId(fg, out _) : 0;
        uint targetThread = GetWindowThreadProcessId(handle, out _);
        bool attachedFg = fgThread != 0 && fgThread != curThread && AttachThreadInput(curThread, fgThread, true);
        bool attachedTarget = targetThread != 0 && targetThread != curThread && AttachThreadInput(curThread, targetThread, true);
        try
        {
            BringWindowToTop(handle);
            SetForegroundWindow(handle);
        }
        finally
        {
            if (attachedTarget) AttachThreadInput(curThread, targetThread, false);
            if (attachedFg) AttachThreadInput(curThread, fgThread, false);
        }
        return GetForegroundWindow() == handle;
    }

    public static bool IsOriginal(nint handle, uint expected) =>
        GetWindowThreadProcessId(handle, out uint pid) != 0 && pid == expected;

    public static nint RootAt(Point point) => GetAncestor(WindowFromPoint(point), 2);
    private static bool IsCloaked(nint window) =>
        DwmGetWindowAttribute(window, 14 /* cloaked */, out uint value, 4) == 0 && value != 0;

    private delegate bool EnumCallback(nint window, nint data);
    [DllImport("user32")] private static extern bool EnumWindows(EnumCallback callback, nint data);
    [DllImport("user32")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32")] private static extern bool IsIconic(nint window);
    [DllImport("user32")] private static extern bool ShowWindow(nint window, int cmdShow);
    [DllImport("user32")] private static extern bool BringWindowToTop(nint window);
    [DllImport("user32")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32")] private static extern bool AllowSetForegroundWindow(uint processId);
    [DllImport("user32")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
    [DllImport("kernel32")] private static extern uint GetCurrentThreadId();
    [DllImport("user32")] private static extern bool GetClientRect(nint window, out Rect rect);
    [DllImport("user32")] internal static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32")] private static extern bool ClientToScreen(nint window, ref Point point);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32")] public static extern nint GetForegroundWindow();
    [DllImport("user32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetWindowTextW(nint window, [Out] char[] text, int maxCount);
    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out Rect value, int size);
    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out uint value, int size);
}
