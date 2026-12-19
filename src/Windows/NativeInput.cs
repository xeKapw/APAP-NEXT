using System.Runtime.InteropServices;
using Apap.Core;

namespace Apap.Windows;

internal enum PointerButton : uint { Left = 1, Right = 2, Middle = 16 }

// Only InputLoop invokes this on its own high-priority thread. Delivery counts feed
// diagnostics; callers never receive a "success" which could stand in for a visible result.
internal sealed class NativeInput
{
    private long _errors;
    private Pixel? _virtualCursor;

    public long Errors => Interlocked.Read(ref _errors);
    public void Fault() => Interlocked.Increment(ref _errors);
    public void ResetPointer() => _virtualCursor = null;

    public static int Key(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return 0;
        name = name.Trim();
        if (name.Length == 1)
        {
            char c = char.ToUpperInvariant(name[0]);
            return c switch
            {
                >= 'A' and <= 'Z' or >= '0' and <= '9' => c,
                ';' => 0xBA, '=' => 0xBB, ',' => 0xBC, '-' => 0xBD,
                '.' => 0xBE, '/' => 0xBF, '\x60' => 0xC0, '[' => 0xDB,
                '\\' => 0xDC, ']' => 0xDD, '\'' => 0xDE, _ => 0
            };
        }
        if (name[0] is 'f' or 'F' && int.TryParse(name.AsSpan(1), out int f) && f is >= 1 and <= 24)
            return 0x6F + f;
        return name.ToUpperInvariant() switch
        {
            "TAB" => 0x09, "BACK" or "BACKSPACE" => 8,
            "RETURN" or "ENTER" => 13, "CAPSLOCK" => 20, "ESC" or "ESCAPE" => 27,
            "SPACE" or "SPACEBAR" => 32, "PGUP" or "PAGEUP" => 33, "PGDN" or "PAGEDOWN" => 34,
            "END" => 35, "HOME" => 36, "LEFT" => 37, "UP" => 38, "RIGHT" => 39, "DOWN" => 40,
            "INSERT" or "INS" => 45, "DELETE" or "DEL" => 46, "PAUSE" or "BREAK" => 19,
            "SHIFT" or "LSHIFT" or "LEFTSHIFT" => 0xA0, "RSHIFT" or "RIGHTSHIFT" => 0xA1,
            "CTRL" or "CONTROL" or "LCTRL" or "LEFTCTRL" => 0xA2, "RCTRL" or "RIGHTCTRL" => 0xA3,
            "ALT" or "LALT" or "LEFTALT" => 0xA4, "RALT" or "RIGHTALT" => 0xA5,
            _ => 0
        };
    }

    public void Keyboard(Client target, InputChannel channel, int virtualKey, bool up)
    {
        uint code = MapVirtualKeyW((uint)virtualKey, 4); // MAPVK_VK_TO_VSC_EX
        uint scan = code & 0xFF;
        bool extended = (code >> 8) == 0xE0;
        if (channel == InputChannel.PostMessage)
        {
            int key = virtualKey switch
            {
                0xA0 or 0xA1 => 0x10,
                0xA2 or 0xA3 => 0x11,
                0xA4 or 0xA5 => 0x12,
                _ => virtualKey
            };
            uint flags = 1 | (scan << 16) | (extended ? 1u << 24 : 0) | (up ? 0xC0000000u : 0);
            uint down = key == 0x12 ? 0x104u : 0x100u;
            Message(target, down + (up ? 1u : 0), (uint)key, flags);
        }
        else
        {
            var keyboard = new KeyPacket
            {
                Virtual = (ushort)(scan == 0 ? virtualKey : 0),
                Scan = (ushort)scan,
                Flags = (extended ? 1u : 0) | (up ? 2u : 0) | (scan == 0 ? 0 : 8u)
            };
            Submit(target, new Packet { Type = 1, Key = keyboard }, up);
        }
    }

    public void Move(Client target, InputChannel channel, Pixel position, uint buttons = 0)
    {
        if (channel == InputChannel.PostMessage)
        {
            Message(target, 0x200, buttons, Pack(position.X, position.Y));
            _virtualCursor = position;
            return;
        }
        // Normalize against the entire virtual screen. Its origin is not necessarily (0,0).
        int left = GetSystemMetrics(76), top = GetSystemMetrics(77);
        int width = GetSystemMetrics(78), height = GetSystemMetrics(79);
        int x = Normalize(target.X + position.X - left, width);
        int y = Normalize(target.Y + position.Y - top, height);
        Mouse(target, x, y, 0, 0x8000 | 0x4000 | 1);
    }

    public void Button(Client target, InputChannel channel, Pixel position, PointerButton button, bool up)
    {
        if (channel == InputChannel.PostMessage)
        {
            uint down = button switch { PointerButton.Middle => 0x207u, PointerButton.Right => 0x204u, _ => 0x201u };
            Message(target, down + (up ? 1u : 0), up ? 0 : (uint)button, Pack(position.X, position.Y));
        }
        else
        {
            uint down = button switch { PointerButton.Middle => 32u, PointerButton.Right => 8u, _ => 2u };
            Mouse(target, 0, 0, 0, down << (up ? 1 : 0), up);
        }
    }

    public void Scroll(Client target, InputChannel channel, Pixel position, int delta)
    {
        if (channel == InputChannel.PostMessage)
        {
            // WM_MOUSEWHEEL uses screen pixels rather than client pixels.
            Message(target, 0x20A, (uint)(delta << 16), Pack(target.X + position.X, target.Y + position.Y));
            return;
        }
        Move(target, channel, position);
        Mouse(target, 0, 0, unchecked((uint)delta), 0x800);
    }

    public void Turn(Client target, InputChannel channel, int dx)
    {
        if (channel == InputChannel.SendInput)
        {
            Mouse(target, dx, 0, 0, 0x2000 | 1); // relative, NOCOALESCE
            return;
        }
        // Window messages have no raw relative mode. Keep a window-local cursor.
        var center = new Pixel(target.Width / 2, target.Height / 2);
        var start = _virtualCursor ?? center;
        if (_virtualCursor is null || (long)start.X + dx < 0 || (long)start.X + dx >= target.Width)
        {
            Move(target, channel, center);
            start = center;
        }
        Move(target, channel, target.Clamp(new(start.X + dx, start.Y)));
    }

    private void Mouse(Client target, int dx, int dy, uint data, uint flags, bool releasing = false) =>
        Submit(target, new Packet { Mouse = new MousePacket { X = dx, Y = dy, Data = data, Flags = flags } }, releasing);

    private unsafe void Submit(Client target, Packet packet, bool releasing = false)
    {
        // Focus may have changed between cursor placement and button-down.
        // A key-up or button-up must still go through its original channel.
        if (!releasing && !target.Foreground) return;
        if (SendInput(1, ref packet, sizeof(Packet)) != 1) Fault();
    }

    private void Message(Client target, uint code, uint wParam, uint lParam)
    {
        if (WindowTarget.IsOriginal(target.Handle, target.ProcessId) &&
            !PostMessageW(target.Handle, code, wParam, unchecked((nint)(int)lParam))) Fault();
    }

    private static uint Pack(int x, int y) => (uint)((ushort)x | (y << 16));
    private static int Normalize(int value, int size) =>
        (int)Math.Clamp((value * 65536L + 32768L) / Math.Max(1, size), 0L, 65535L);

    // Native INPUT for the win-x64 target: type + 4 bytes of padding, then a 32-byte union.
    [StructLayout(LayoutKind.Explicit)]
    private struct Packet
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public KeyPacket Key;
        [FieldOffset(8)] public MousePacket Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyPacket
    {
        public ushort Virtual, Scan;
        public uint Flags, Time;
        public nuint Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MousePacket
    {
        public int X, Y;
        public uint Data, Flags, Time;
        public nuint Extra;
    }

    [DllImport("user32")] private static extern uint SendInput(uint count, ref Packet packet, int size);
    [DllImport("user32")] private static extern uint MapVirtualKeyW(uint virtualKey, uint mode);
    [DllImport("user32")] private static extern bool PostMessageW(nint handle, uint message, nuint wParam, nint lParam);
    [DllImport("user32")] private static extern int GetSystemMetrics(int index);
}
