using System.Runtime.InteropServices;

namespace Apap.Windows;

// Only listen while browsing the large map. No mouse capture, injection or suppression.
public sealed class MapGesture
{
    private nint _game;
    private const uint LeftDown = 1, LeftUp = 2, Wheel = 0x400;
    private bool _registered, _pressed;
    public bool Dragging { get; private set; }

    public void Watch(nint overlay, long game)
    {
        if (_game != (nint)game)
        {
            _game = (nint)game;
            _pressed = Dragging = game != 0 && GetAsyncKeyState(1) < 0 && OverGame();
        }
        if (_registered == (game != 0)) return;
        // Generic Desktop / mouse. If registration fails, the visual check still works.
        var device = new Device(1, 2, game == 0 ? 1u : 0x100u, game == 0 ? 0 : overlay);
        if (RegisterRawInputDevices(ref device, 1, (uint)Marshal.SizeOf<Device>())) _registered = game != 0;
    }

    public bool Changed(int message, nint input)
    {
        if (message != 0xff || _game == 0 || !_registered) return false;
        uint header = (uint)(8 + 2 * IntPtr.Size), size = header + 24;
        if (GetRawInputData(input, 0x10000003, out var packet, ref size, header) != header + 24 || packet.Type != 0) return false;
        if ((packet.Buttons & LeftUp) != 0)
        {
            if (Release()) return true;
        }
        if ((packet.Buttons & (LeftDown | Wheel)) != 0)
        {
            bool overGame = OverGame();
            if ((packet.Buttons & LeftDown) != 0) _pressed = overGame;
            if ((packet.Buttons & Wheel) != 0 && overGame) return true;
        }
        if (!_pressed || Dragging || (packet.X == 0 && packet.Y == 0)) return false;
        Dragging = true;
        return true;
    }

    private bool OverGame() => WindowTarget.GetForegroundWindow() == _game &&
        GetCursorPos(out var point) && WindowTarget.RootAt(point) == _game;

    public bool Released() => _pressed && GetAsyncKeyState(1) >= 0 && Release();

    private bool Release()
    {
        bool dragged = Dragging;
        _pressed = Dragging = false;
        return dragged;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Device(ushort Page, ushort Usage, uint Flags, nint Window);
    [StructLayout(LayoutKind.Sequential)]
    private struct Packet
    {
        public uint Type, Size;
        public nint Device, Param;
        public uint Flags, Buttons, RawButtons;
        public int X, Y;
        public uint Extra;
    }
    [DllImport("user32")] private static extern bool RegisterRawInputDevices(ref Device device, uint count, uint size);
    [DllImport("user32")] private static extern uint GetRawInputData(nint input, uint command, out Packet packet, ref uint size, uint header);
    [DllImport("user32")] private static extern bool GetCursorPos(out WindowTarget.Point point);
    [DllImport("user32")] private static extern short GetAsyncKeyState(int key);
}
