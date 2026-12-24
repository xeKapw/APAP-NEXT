using System.Runtime.InteropServices;
using System.Text;

namespace Apap.Windows;

// The child first opens a launcher. Fit the actual game after it creates its window,
// and restore its client area when the display mode or size changes.
public sealed class ChildGameWindow
{
    private Client _game;
    private string _path = "";
    private ChildWindowFit _fit = new();

    public bool? Check(string gamePath, out string dimensions)
    {
        dimensions = "";
        if (string.IsNullOrWhiteSpace(gamePath)) return null;
        using var dpi = new WindowTarget.PhysicalPixels();
        if (_path != gamePath || !WindowTarget.TryMeasure(_game.Handle, out var client) || client.ProcessId != _game.ProcessId)
        {
            var window = WindowTarget.Find(new(ProcessName: Path.GetFileNameWithoutExtension(gamePath)));
            if (!WindowTarget.TryMeasure(window, out client)) return null;
            using var process = GameDevice.OpenProcess(0x1000, false, client.ProcessId);
            var path = new StringBuilder(32768);
            int size = path.Capacity;
            if (process.IsInvalid || !GameDevice.QueryFullProcessImageNameW(process, 0, path, ref size) ||
                !gamePath.Equals(path.ToString(), StringComparison.OrdinalIgnoreCase)) return null;
            _path = gamePath;
            _game = client;
            _fit = new();
        }
        if (!_fit.CanMeasure(client.Width, client.Height)) return null;
        var hwnd = client.Handle;
        const int styleIndex = -16;
        uint style = unchecked((uint)GetWindowLongPtrW(hwnd, styleIndex));
        if (style == 0 || (style & 0x40000000u) != 0) return null; // Never convert a child control.
        uint borderless = ChildWindowFit.Borderless(style);
        int width = GetSystemMetrics(0), height = GetSystemMetrics(1); // Primary display of this session.
        if (width <= 0 || height <= 0) return null;
        bool zoomed = IsZoomed(hwnd);
        bool sized = style == borderless && !zoomed && client.Width == width && client.Height == height;
        var result = _fit.Observe(sized && client is { X: 0, Y: 0 });
        if (result == WindowFit.Wait) return null;
        if (result is WindowFit.Ready or WindowFit.Exhausted)
        {
            bool fullHd = width == 1920 && height == 1080;
            dimensions = $"desktop={width}x{height} client={client.Width}x{client.Height} origin={client.X},{client.Y} style={style:X8}";
            if (!fullHd) dimensions += " desktopMismatch expected=1920x1080";
            return result == WindowFit.Ready && fullHd;
        }
        if (zoomed) ShowWindowAsync(hwnd, 9); // SW_RESTORE
        else
        {
            if (style != borderless) SetWindowLongPtrW(hwnd, styleIndex, unchecked((nint)borderless));
            SetWindowPos(hwnd, 0, 0, 0, width, height, 0x4034); // Async frame change, no activation or z-order change.
        }
        return null;
    }

    [DllImport("user32")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32")] private static extern bool IsZoomed(nint hwnd);
    [DllImport("user32")] private static extern bool ShowWindowAsync(nint hwnd, int command);
    [DllImport("user32")] private static extern nint GetWindowLongPtrW(nint hwnd, int index);
    [DllImport("user32")] private static extern nint SetWindowLongPtrW(nint hwnd, int index, nint value);
    [DllImport("user32")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
}
