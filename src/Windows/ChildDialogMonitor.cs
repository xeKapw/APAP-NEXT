using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Apap.Windows;

public sealed class ChildDialogMonitor
{
    private (nint Window, uint Pid) _seen;
    public void Reset() => _seen = default;

    public string? Check(Func<Func<bool>, bool> admit)
    {
        nint window = WindowTarget.GetForegroundWindow();
        if (window == 0 || Class(window) != "#32770" || GetWindowThreadProcessId(window, out uint pid) == 0 ||
            pid == 0 || pid == Environment.ProcessId)
        {
            Reset();
            return null;
        }
        if (_seen == (window, pid)) return null;
        _seen = (window, pid);
        var title = new StringBuilder(128);
        GetWindowTextW(window, title, title.Capacity);
        if (!ChildDialogRule.Title(title.ToString()) || !KnownImage(pid)) return "session.cleanUnknown";

        int buttons = 0;
        bool code = false, ok = false;
        EnumChildWindows(window, (child, _) =>
        {
            if (!IsWindowVisible(child)) return true;
            switch (Class(child))
            {
                case "Button":
                    buttons++;
                    ok = GetDlgCtrlID(child) == 1 && IsWindowEnabled(child) &&
                        Text(child) is "确定" or "OK" or "確定";
                    break;
                case "Static":
                    code |= Text(child).Contains("0xc0000142", StringComparison.OrdinalIgnoreCase);
                    break;
            }
            return true;
        }, 0);
        if (!ChildDialogRule.Accept(buttons, ok, code)) return "session.cleanUnknown";
        return admit(() => WindowTarget.GetForegroundWindow() == window &&
            GetWindowThreadProcessId(window, out var current) != 0 && current == pid &&
            PostMessageW(window, 0x10, 0, 0)) ? "session.cleanSent" : "session.cleanUnknown";
    }

    static bool KnownImage(uint pid)
    {
        try
        {
            using var process = Process.GetProcessById((int)pid);
            using var self = Process.GetCurrentProcess();
            if (process.SessionId != self.SessionId) return false;
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                @"SogouInput\shell_ext\sdk\wallpaper\1.0.0.18\kmenureg.exe");
            if (!string.Equals(process.MainModule?.FileName, path, StringComparison.OrdinalIgnoreCase)) return false;
            using var file = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(file)) ==
                "1244DD737D7524311A389A5004BA4D23F1292429707CF1DC12CAE076E2913528";
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException
            or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return false; }
    }

    static string Class(nint window)
    {
        var buffer = new StringBuilder(64);
        GetClassNameW(window, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    static string Text(nint window)
    {
        var buffer = new StringBuilder(512);
        return SendMessageTimeoutW(window, 13, buffer.Capacity, buffer, 2, 80, out _) == 0
            ? "" : buffer.ToString().Trim();
    }

    delegate bool Visit(nint window, nint data);
    [DllImport("user32")] static extern bool EnumChildWindows(nint window, Visit callback, nint data);
    [DllImport("user32")] static extern bool IsWindowVisible(nint window);
    [DllImport("user32")] static extern bool IsWindowEnabled(nint window);
    [DllImport("user32")] static extern int GetDlgCtrlID(nint window);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32")] static extern bool PostMessageW(nint window, uint message, nint w, nint l);
    [DllImport("user32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int GetClassNameW(nint window, StringBuilder buffer, int size);
    [DllImport("user32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int GetWindowTextW(nint window, StringBuilder buffer, int size);
    [DllImport("user32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern nint SendMessageTimeoutW(nint window, uint message, nint size, [Out] StringBuilder text,
        uint flags, uint timeout, out nint result);
}
