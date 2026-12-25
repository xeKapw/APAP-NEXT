using System.Runtime.InteropServices;

namespace Apap.Windows;

public static class WindowAppearance
{
    // Raise only within the parent's child windows. Keep focus, visibility and layout unchanged.
    public static bool RaiseChild(nint child)
    {
        const uint noSize = 1, noMove = 2, noActivate = 0x10;
        return child != 0 && SetWindowPos(child, 0, 0, 0, 0, 0, noSize | noMove | noActivate);
    }

    [DllImport("user32")]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);

    public static void RoundCorners(nint window)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        const int cornerPreference = 33, round = 2;
        int result = DwmSetWindowAttribute(window, cornerPreference, round, sizeof(int));
        if (result < 0) System.Diagnostics.Trace.TraceWarning("Window corners: 0x{0:X8}", result);
    }

    [DllImport("dwmapi")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, in int value, int size);
}
