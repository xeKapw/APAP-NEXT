using System.Runtime.InteropServices;
using Apap.Core;

namespace Apap.Windows;

public static class OverlayWindow
{
    public static PixelRect? Bounds(long id) => id != 0 && WindowTarget.TryMeasure((nint)id, out var c) &&
        c.Foreground && c.Width > 0 && c.Height > 0 ? new(c.X, c.Y, c.Width, c.Height) : null;

    public static bool Prepare(nint window)
    {
        const int extended = -20;
        SetWindowLongPtrW(window, extended, GetWindowLongPtrW(window, extended) | 0x08000000 | 0x80);
        return SetWindowDisplayAffinity(window, 0x11);
    }

    public static void Place(nint window, PixelRect area, bool through)
    {
        const int extended = -20, transparent = 0x20;
        var old = GetWindowLongPtrW(window, extended);
        var next = through ? old | transparent : old & ~transparent;
        if (next != old) SetWindowLongPtrW(window, extended, next);
        SetWindowPos(window, -1, area.X, area.Y, area.Width, area.Height, 0x10 | 0x400);
    }

    [DllImport("user32")] private static extern nint GetWindowLongPtrW(nint window, int index);
    [DllImport("user32")] private static extern nint SetWindowLongPtrW(nint window, int index, nint value);
    [DllImport("user32")] private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);
    [DllImport("user32")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int w, int h, uint flags);
}
