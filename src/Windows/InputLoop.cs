using System.Diagnostics;
using System.Runtime.InteropServices;
using Apap.Core;

namespace Apap.Windows;

/// <summary>
/// One producer boundary for the engine and capture loop. All native dispatch, deadlines,
/// hotkey messages and key-ups remain on one thread, including during shutdown.
/// </summary>
internal sealed class InputLoop : IDisposable
{
    private const int HotkeyId = 0x4150;
    private const int ShotKeyId = HotkeyId + 1;
    private const uint ShotKey = 0x77; // F8
    private const uint HotkeyMessage = 0x312;
    private const int MaxHoldMs = 2000;
    private readonly Lock _gate = new();
    private readonly AutoResetEvent _signal = new(false);
    private readonly Queue<InputAction> _queue = new();
    private readonly Thread _thread;
    private readonly Action _emergency;
    private readonly Action? _screenshot;
    private volatile bool _shotRegistered;
    public bool ScreenshotKeyReady => _shotRegistered;
    private readonly NativeInput _native = new();
    private bool _closing;
    private long _owner, _revision, _captureId;
    private Client _target;
    private InputSettings _settings = new();
    private int _configuredStop;

    // Only the worker mutates these. A revision change releases against the OLD
    // window and channel before adopting another target or accepting its actions.
    private readonly Dictionary<int, (long Until, long HardLimit)> _keys = new();
    private MouseHold? _mouse;
    private Client _client;
    private InputSettings _channels = new();
    private int _stopKey;
    private bool _down, _foreground;
    private volatile int _heldCount;
    private volatile bool _registered;
    private long _lastActionMs;
    private static long Now => Stopwatch.GetElapsedTime(0).Ticks / TimeSpan.TicksPerMillisecond;

    public int HeldCount => _heldCount;
    public bool HotkeyReady => _registered;
    public long Errors => _native.Errors;
    public long LastActionMs => Interlocked.Read(ref _lastActionMs);
    internal static bool ShiftDown() => GetAsyncKeyState(0x10) < 0;

    public InputLoop(Action onEmergency, string stopKey, Action? screenshot)
    {
        _emergency = onEmergency;
        _screenshot = screenshot;
        _configuredStop = NativeInput.Key(stopKey);
        _thread = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "APAP input" };
        _thread.Start();
    }

    public void Configure(DeviceOptions options)
    {
        lock (_gate)
        {
            if (_closing) return;
            _settings = options.Input ?? new();
            _configuredStop = NativeInput.Key(options.StopKey);
            _target = default;
            _captureId = 0;
            Invalidate();
        }
    }

    public void Bind(Client target, long captureId)
    {
        lock (_gate)
        {
            if (_closing || (_captureId == captureId && _target.Matches(target))) return;
            _target = target;
            _captureId = captureId;
            Invalidate();
        }
    }

    public void Claim(long runId)
    {
        lock (_gate)
        {
            if (_closing || runId <= 0 || runId == _owner) return;
            _owner = runId;
            Invalidate();
        }
    }

    public void Revoke(long runId)
    {
        lock (_gate)
        {
            if (_closing || runId != _owner) return;
            _owner = 0;
            Invalidate();
        }
    }

    public void Send(long runId, InputAction action)
    {
        lock (_gate)
        {
            if (_closing || runId == 0 || _owner != runId) return;
            if (action.Kind == InputKind.ReleaseAll)
            {
                Invalidate();
                return;
            }
            if (_target.Handle == 0) return;
            // A delayed recognition result from a previous surface must not
            // control the newly bound client. Only releases cross this boundary.
            if (action.Kind != InputKind.Release && (_captureId == 0 || action.CaptureId != _captureId)) return;
            _queue.Enqueue(action);
            _signal.Set();
        }
    }

    private void Invalidate()
    {
        _queue.Clear();
        Interlocked.Increment(ref _revision);
        _signal.Set();
    }

    private void Run()
    {
        using var dpi = new WindowTarget.PhysicalPixels();
        long activeRevision = -1;
        nint signal = _signal.SafeWaitHandle.DangerousGetHandle();
        try
        {
            while (true)
            {
                InputAction? next;
                long revision;
                Client target;
                InputSettings channels;
                int stop;
                lock (_gate)
                {
                    if (_closing) return;
                    revision = _revision;
                    target = _target;
                    channels = _settings;
                    stop = _configuredStop;
                    next = _queue.TryDequeue(out var action) ? action : null;
                }

                try
                {
                    if (revision != activeRevision)
                    {
                        ReleaseAll();
                        _client = target;
                        _channels = channels;
                        _foreground = target.Handle != 0 && target.Foreground;
                        if (_stopKey != stop) SetHotkey(stop);
                        activeRevision = revision;
                    }
                    if (StopPressed())
                    {
                        lock (_gate)
                        {
                            _owner = 0;
                            Invalidate();
                        }
                        ReleaseAll();
                        _emergency();
                        continue;
                    }

                    if (_client.Handle != 0 && (_heldCount != 0 || next.HasValue))
                    {
                        if (!CheckTarget(next.HasValue || _mouse is not null))
                        {
                            ReleaseAll();
                            lock (_gate)
                            {
                                if (activeRevision == _revision) Invalidate();
                            }
                            continue;
                        }
                        if (activeRevision != Interlocked.Read(ref _revision)) continue;
                        Advance();
                        if (next is { } packet && activeRevision == Interlocked.Read(ref _revision))
                            Dispatch(packet);
                        _heldCount = _keys.Count + (_mouse is null ? 0 : 1);
                    }
                }
                catch (Exception)
                {
                    // An OS delivery error is diagnostic only. Leave the decision to the next observation.
                    _native.Fault();
                    ReleaseAll();
                }

                if (next.HasValue) continue;
                // QS_HOTKEY + MWMO_INPUTAVAILABLE. Deadlines do not depend on another frame.
                uint delay = _heldCount > 0 ? 4u : !_registered && _stopKey != 0 ? 8u : uint.MaxValue;
                if (MsgWaitForMultipleObjectsEx(1, ref signal, delay, 0x80, 4) == uint.MaxValue)
                {
                    _native.Fault();
                    _signal.WaitOne(4);
                }
            }
        }
        finally
        {
            ReleaseAll();
            if (_registered) UnregisterHotKey(0, HotkeyId);
            if (_shotRegistered) UnregisterHotKey(0, ShotKeyId);
            _shotRegistered = _registered = false;
            _signal.Dispose();
        }
    }

    private bool CheckTarget(bool measure)
    {
        bool active = _client.Foreground;
        if (_foreground && !active) return false;
        _foreground = active;
        // Key expiry must not wait on the compositor for a window rectangle.
        if (!measure) return WindowTarget.IsOriginal(_client.Handle, _client.ProcessId);
        if (!WindowTarget.TryMeasure(_client.Handle, out var current) || !_client.Matches(current)) return false;
        _client = current;
        return true;
    }

    private void SetHotkey(int key)
    {
        if (_registered) UnregisterHotKey(0, HotkeyId);
        if (_shotRegistered) UnregisterHotKey(0, ShotKeyId);
        _stopKey = key;
        _down = false;
        // VK_F12 is reserved by Windows for the debugger.
        _registered = key is not (0 or 0x7B) && RegisterHotKey(0, HotkeyId, 0x4000 /* no repeat */, (uint)key);
        _shotRegistered = _screenshot != null && key != ShotKey &&
            RegisterHotKey(0, ShotKeyId, 0x4000 | 0x0002 | 0x0004, ShotKey); // Ctrl+Shift+F8
    }

    private bool StopPressed()
    {
        bool stop = false;
        if (_stopKey != 0 && !_registered)
        {
            // If another application registered the shortcut, sample only the selected stop key.
            bool previous = _down;
            _down = GetAsyncKeyState(_stopKey) < 0;
            stop = _down && !previous;
        }
        while (PeekMessageW(out var message, -1, HotkeyMessage, HotkeyMessage, 1))
        {
            if (message.WParam == HotkeyId && ((long)message.LParam >> 16) == _stopKey) stop = true;
            if (message.WParam == ShotKeyId && _shotRegistered && !stop) _screenshot?.Invoke();
        }
        return stop;
    }

    private void Dispatch(InputAction action)
    {
        InputChannel channel = action.Kind switch
        {
            InputKind.Click => _channels.Click,
            InputKind.Drag => _channels.Drag,
            InputKind.Scroll => _channels.Scroll,
            InputKind.Turn => _channels.Turn,
            _ => _channels.Keyboard
        };
        if ((action.ForegroundOnly || channel != InputChannel.PostMessage) && !_foreground && action.Kind != InputKind.Release) return;
        var start = _client.Clamp(action.From);
        Interlocked.Exchange(ref _lastActionMs, Environment.TickCount64);
        switch (action.Kind)
        {
            case InputKind.Release:
                ReleaseKey(NativeInput.Key(action.Key));
                break;
            case InputKind.Hold:
            case InputKind.Tap:
                int key = NativeInput.Key(action.Key);
                if (key == 0) { _native.Fault(); break; }
                if (action.Kind == InputKind.Tap) ReleaseKey(key);
                int duration = Duration(action, action.Kind == InputKind.Tap ? 45 : 300);
                long now = Now;
                bool held = _keys.TryGetValue(key, out var timed);
                long limit = action.Kind == InputKind.Hold ? now + MaxHoldMs : (held ? timed.HardLimit : now + MaxHoldMs);
                _keys[key] = (Math.Min(limit, now + duration), limit);
                if (!held) _native.Keyboard(_client, channel, key, false);
                break;
            case InputKind.Click:
            case InputKind.Drag:
                ReleasePointer();
                var end = action.Kind == InputKind.Drag ? _client.Clamp(action.To) : start;
                var button = action.Key?.ToLowerInvariant() switch
                {
                    "middle" or "mbutton" => PointerButton.Middle,
                    "right" or "rbutton" => PointerButton.Right,
                    _ => PointerButton.Left
                };
                var ms = Duration(action, action.Kind == InputKind.Click ? 80 : 280);
                // Move cursor first and let game UI process hover before pressing mouse down,
                // preventing clicks from firing at the previous/stale cursor coordinate or mid-hover.
                int hoverMs = action.Kind == InputKind.Click ? 90 : 45;
                if (button == PointerButton.Middle) hoverMs = 0;
                else _native.Move(_client, channel, start);
                _mouse = new MouseHold(channel, button, start, end, Now + hoverMs, ms);
                break;
            case InputKind.Scroll:
                _native.Scroll(_client, channel, start, action.Value);
                break;
            case InputKind.Turn:
                _native.Turn(_client, channel, action.Value);
                break;
        }
    }

    private static int Duration(InputAction action, int fallback) =>
        Math.Clamp(action.DurationMs <= 0 ? fallback : action.DurationMs, 1, MaxHoldMs);

    private void Advance()
    {
        long now = Now;
        foreach (var (key, expires) in _keys)
            if (now >= expires.Until) ReleaseKey(key); // Dictionary supports removal during enumeration.

        if (_mouse is not { } button) return;
        if (!button.Pressed)
        {
            if (now < button.PressAt) return;
            button.Pressed = true;
            if (button.Button != PointerButton.Middle) _native.Move(_client, button.Channel, button.Start);
            _native.Button(_client, button.Channel, button.Start, button.Button, false);
            return;
        }
        double t = Math.Clamp((double)(now - button.PressAt) / button.Duration, 0, 1);
        var position = new Pixel(
            button.Start.X + (int)Math.Round((button.End.X - button.Start.X) * t),
            button.Start.Y + (int)Math.Round((button.End.Y - button.Start.Y) * t));
        if (button.Position != position)
        {
            _native.Move(_client, button.Channel, position, (uint)button.Button);
            button.Position = position;
        }
        if (t >= 1) ReleasePointer();
    }

    private void ReleaseKey(int key)
    {
        if (!_keys.Remove(key)) return;
        try { _native.Keyboard(_client, _channels.Keyboard, key, true); }
        catch (Exception) { _native.Fault(); }
    }

    private void ReleasePointer()
    {
        if (_mouse is not { } button) return;
        _mouse = null;
        if (!button.Pressed) return;
        try { _native.Button(_client, button.Channel, button.Position, button.Button, true); }
        catch (Exception) { _native.Fault(); }
    }

    private void ReleaseAll()
    {
        foreach (var key in _keys.Keys) ReleaseKey(key);
        ReleasePointer();
        _native.ResetPointer();
        _heldCount = 0;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_closing) return;
            _closing = true;
            Invalidate();
        }
        if (Thread.CurrentThread != _thread) _thread.Join();
    }

    private sealed class MouseHold(InputChannel channel, PointerButton button, Pixel start, Pixel end, long pressAt, int duration)
    {
        public readonly InputChannel Channel = channel;
        public readonly PointerButton Button = button;
        public readonly Pixel Start = start;
        public readonly Pixel End = end;
        public readonly long PressAt = pressAt;
        public readonly int Duration = duration;
        public bool Pressed;
        public Pixel Position = start;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Hwnd;
        public uint Id;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public WindowTarget.Point Point;
        public uint Private;
    }

    [DllImport("user32")] private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint vk);
    [DllImport("user32")] private static extern bool UnregisterHotKey(nint hwnd, int id);
    [DllImport("user32")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("user32")] private static extern bool PeekMessageW(out Message msg, nint hwnd, uint first, uint last, uint flags);
    [DllImport("user32")] private static extern uint MsgWaitForMultipleObjectsEx(
        uint count, ref nint handles, uint milliseconds, uint wakeMask, uint flags);
}
