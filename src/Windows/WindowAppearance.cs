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

    public static bool RoundChildBottom(nint child, int width, int height, int radius)
    {
        // Extend the upper arc outside the child. GDI excludes the right and bottom edges.
        int r = Math.Min(radius, Math.Min(width / 2, height));
        var region = CreateRoundRectRgn(0, -r, width + 1, height + 1, 2 * r, 2 * r);
        if (region == 0) return false;
        if (SetWindowRgn(child, region, true) != 0) return true; // Windows owns the region.
        DeleteObject(region);
        return false;
    }

    [DllImport("gdi32")]
    private static extern nint CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);
    [DllImport("user32")]
    private static extern int SetWindowRgn(nint hwnd, nint region, bool redraw);
    [DllImport("gdi32")]
    private static extern bool DeleteObject(nint handle);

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
