using System.Runtime.InteropServices;

namespace Apap.Windows;

public static class WindowAppearance
{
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
