using System.Diagnostics;
using Apap.Core;

namespace Apap.Windows;

/// <summary>One client binding, one replaceable BGRA slot and one independently scheduled input owner.</summary>
public sealed partial class GameDevice : IDisposable
{
    public static bool ShiftDown() => InputLoop.ShiftDown();
    public static void RequestShutdown()
    {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/s /t 0")
        {
            UseShellExecute = false, CreateNoWindow = true
        });
        if (process == null) throw new DataError("wf.powerFailed");
    }

    private static readonly Lock ClientLaunch = new();
    private static readonly CaptureMode[] Automatic =
        [CaptureMode.Wgc, CaptureMode.Dxgi, CaptureMode.Gdi, CaptureMode.PrintWindow];

    private readonly Lock _slot = new();
    private readonly AutoResetEvent _changed = new(false);
    private readonly InputLoop _input;
    private readonly Thread _worker;
    private volatile DeviceOptions _options = new();
    private volatile DeviceStatus _status = new();
    private volatile bool _shutdown;
    private volatile bool _previewOnly;
    private Frame? _latest;
    private long _sequence;

    public GameDevice(Action onEmergency, Action? onScreenshot = null, Action? onQuickCapture = null,
        bool globalHotkeys = true)
    {
        ArgumentNullException.ThrowIfNull(onEmergency);
        _input = new(onEmergency, _options.StopKey, onScreenshot, onQuickCapture, globalHotkeys);
        _worker = new Thread(CaptureLoop) { IsBackground = true, Name = "APAP capture" };
        _worker.SetApartmentState(ApartmentState.MTA);
        AppDomain.CurrentDomain.ProcessExit += Exiting;
        AppDomain.CurrentDomain.UnhandledException += Unhandled;
        _worker.Start();
    }

    public static IReadOnlyList<WindowInfo> Windows() => WindowTarget.List();

    public static void CheckBindings(string stopKey, IEnumerable<string> names)
    {
        int stop = NativeInput.Key(stopKey);
        var keys = names.Select(NativeInput.Key).ToArray();
        if (stop == 0 || keys.Contains(0)) throw new DataError("settings.invalidKey");
        if (keys.Contains(stop) || keys.Contains(InputLoop.QuickCaptureKey))
            throw new DataError("settings.hotkeyConflict");
    }

    public static void CheckShortcuts(string[] names, string stopKey)
    {
        var keys = names.Select(NativeInput.Shortcut).ToArray();
        if (keys.Distinct().Count() != keys.Length || keys.Any(k => k.Key == NativeInput.Key(stopKey) ||
            k.Key is 0x7A or 0x7B || k == (0x77, 6))) throw new DataError("hud.shortcutConflict");
    }

    public void ConfigureShortcuts(string[] names, Action<int, long> pressed) => _input.ConfigureShortcuts(names, pressed);

    public void Configure(DeviceOptions options, bool previewOnly = false)
    {
        lock (_slot)
        {
            if (_shutdown) return;
            _previewOnly = previewOnly;
            if (ReferenceEquals(_options, options) || _options == options) return;
            _options = options with { };
            _input.Configure(options);
            _latest?.Dispose();
            _latest = null;
            _status = new(State: "device.starting");
            _changed.Set();
        }
    }

    public DeviceStatus Status => _status with
    {
        HotkeyReady = _input.HotkeyReady,
        InputErrors = _input.Errors,
        HeldCount = _input.HeldCount
    };

    /// <summary>The caller owns one reference until Dispose. Static surfaces keep their original time and sequence.</summary>
    public Frame? Acquire()
    {
        lock (_slot) return _latest?.Retain();
    }

    public void Claim(long runId) => _input.Claim(runId);

    public void StopInput() => _input.Dispose();
    public void EmergencyRelease() => _input.EmergencyRelease();
    public Task WaitForReleaseAsync(CancellationToken token) => _input.WaitForReleaseAsync(token);
    public void Revoke(long runId) => _input.Revoke(runId);
    public void Send(long runId, InputAction action) => _input.Send(runId, action);
    public bool FocusWindow() => WindowTarget.TryFocus(_options);

    private static string LocalPath(string path, string errorKey)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException(errorKey);
        string fullPath = Path.GetFullPath(path);
        if (fullPath.StartsWith(@"\\", StringComparison.Ordinal) ||
            new DriveInfo(fullPath[..1]).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new ArgumentException(errorKey);
        return fullPath;
    }

    public static void OpenDirectory(string path)
    {
        string folder = LocalPath(path, "device.directory");
        if (!Directory.Exists(folder)) throw new ArgumentException("device.directory");
        using var opened = Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true, Verb = "open" });
    }

    public static void StartClient(string executable, string? gameProcessName)
    {
        string path = LocalPath(executable, "device.clientPath");
        string launcher = Path.GetFileNameWithoutExtension(path);
        if (string.IsNullOrWhiteSpace(launcher) || path.AsSpan(2).Contains(':') ||
            !string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new ArgumentException("device.clientPath");

        // The selected executable may be a launcher. A running game can take
        // time to display its first window, and a launcher may have no window.
        string client = WindowTarget.NormalizeProcessName(gameProcessName);
        lock (ClientLaunch)
        {
            if (client.Length > 0 && !string.Equals(client, launcher, StringComparison.OrdinalIgnoreCase))
                RequireAbsent(client);
            RequireAbsent(launcher);
            using var started = Process.Start(new ProcessStartInfo(path)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(path)!
            });
        }
    }

    private static void RequireAbsent(string name)
    {
        var matches = Process.GetProcessesByName(name);
        foreach (var process in matches) process.Dispose();
        if (matches.Length != 0) throw new InvalidOperationException("device.clientRunning");
    }

    private void CaptureLoop()
    {
        using var dpi = new WindowTarget.PhysicalPixels();
        try
        {
            while (!_shutdown)
            {
                var options = _options;
                if (options.WindowId == 0 && string.IsNullOrWhiteSpace(options.ProcessName))
                {
                    Publish(options, default, CaptureMode.Auto, "device.idle");
                    _changed.WaitOne();
                    continue;
                }

                try
                {
                    var window = WindowTarget.Find(options);
                    if (!WindowTarget.TryMeasure(window, out var client))
                    {
                        Publish(options, default, CaptureMode.Auto, "device.missing");
                        _changed.WaitOne(850);
                        continue;
                    }
                    if (client.Width <= 0 || client.Height <= 0)
                    {
                        Publish(options, client, CaptureMode.Auto, "device.minimized");
                        _changed.WaitOne(300);
                        continue;
                    }
                    CaptureWindow(options, client);
                }
                catch (Exception)
                {
                    Publish(options, default, CaptureMode.Auto, "device.noFrame");
                    _changed.WaitOne(250);
                }
            }
        }
        finally { _changed.Dispose(); }
    }

    private static IEnumerable<CaptureMode> Sources(CaptureMode preferred)
    {
        if (preferred != CaptureMode.Auto) yield return preferred;
        foreach (var mode in Automatic)
            if (mode != preferred) yield return mode;
    }

    private void CaptureWindow(DeviceOptions options, Client initial)
    {
        foreach (var mode in Sources(options.Capture))
        {
            if (_shutdown || !ReferenceEquals(options, _options)) return;
            Publish(options, initial, mode, "device.starting");
            bool received = false;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    using var source = Capture.Open(mode, initial);
                    if (Pump(options, initial, mode, source, ref received)) return;
                }
                catch (Exception)
                {
                    // Device loss, a destroyed window or an unsupported capture API.
                    // Rebuild a working GPU source once before switching channels.
                }
                Publish(options, initial, mode, _status.State == "device.black" ? "device.black" : "device.noFrame");
                if (!received || mode is not (CaptureMode.Dxgi or CaptureMode.Wgc)) break;
                received = false;
            }
        }
        _changed.WaitOne(450);
    }

    // true means the window, monitor, DPI, size or user selection changed.
    // false means the same target needs a fresh capture source.
    private bool Pump(DeviceOptions options, Client initial, CaptureMode mode, ICapture source, ref bool received)
    {
        long sampleStart = Environment.TickCount64;
        long lastFrame = sampleStart, blackSince = 0, awaitingChange = 0;
        int count = 0;
        double fps = 0;
        while (!_shutdown && ReferenceEquals(options, _options))
        {
            if (!WindowTarget.TryMeasure(initial.Handle, out var current) || !initial.Matches(current))
            {
                Publish(options, default, CaptureMode.Auto, "device.starting");
                return true;
            }

            long start = Environment.TickCount64;
            using var frame = source.Read(current, ++_sequence);
            long now = Environment.TickCount64;
            if (frame?.Content.Width == 0)
            {
                if (blackSince == 0)
                {
                    blackSince = now;
                    Publish(options, current, mode, "device.starting");
                }
            }
            else if (frame is not null)
            {
                lastFrame = frame.CapturedMs;
                blackSince = awaitingChange = 0;
                received = true;
                count++;
                Publish(options, current, mode, "device.live", fps, frame);
            }
            else if (received && blackSince == 0 && now - lastFrame >= 500)
            {
                // WGC and DXGI do not present on a still page. Do not re-stamp or drop it.
                // A long silence after fresh input is a reason to probe the source again.
                Publish(options, current, mode, "device.static", fps, keep: true);
                if (_input.LastActionMs > lastFrame)
                {
                    if (awaitingChange == 0) awaitingChange = now;
                    if (now - awaitingChange > 1200) return false;
                }
            }
            if (blackSince != 0 && now - blackSince >= 350 && _status.State != "device.black")
                Publish(options, current, mode, "device.black");
            if (blackSince != 0 && now - blackSince >= 850) return false;
            if (!received && now - lastFrame > 1800) return false;

            if (now - sampleStart >= 1000)
            {
                fps = Math.Round(count * 1000d / (now - sampleStart), 1);
                count = 0;
                sampleStart = now;
            }
            int interval = _previewOnly ? 120 : mode is CaptureMode.PrintWindow or CaptureMode.Gdi ? 50 : 33;
            _changed.WaitOne((int)Math.Max(1, interval - (now - start)));
        }
        return true;
    }

    private void Publish(DeviceOptions options, Client client, CaptureMode mode, string state,
        double fps = 0, Frame? frame = null, bool keep = false)
    {
        lock (_slot)
        {
            if (_shutdown || !ReferenceEquals(_options, options)) return;
            // The first valid sequence identifies a continuous binding. A dropped
            // source clears it before a new window (even a reused HWND) can be used.
            long captureId = _status.CaptureId;
            if (!keep)
            {
                if (frame is null) captureId = 0;
                else
                {
                    if (captureId == 0) captureId = frame.Sequence;
                    frame.CaptureId = captureId;
                }
                _input.Bind(frame is null ? default : client, captureId);
                _latest?.Dispose();
                _latest = frame?.Retain();
            }
            _status = new(client.Handle, state, mode, client.Width, client.Height,
                client.Handle != 0 && client.Foreground, Fps: fps, CaptureId: captureId);
        }
    }

    private void Exiting(object? sender, EventArgs args) => Dispose();
    private void Unhandled(object sender, UnhandledExceptionEventArgs args) => Dispose();

    public void Dispose()
    {
        lock (_slot)
        {
            if (_shutdown) return;
            _shutdown = true;
            _changed.Set();
            _latest?.Dispose();
            _latest = null;
            _status = new(State: "device.closed");
        }
        _input.Dispose(); // joins the release thread before waiting for GPU cleanup
        AppDomain.CurrentDomain.ProcessExit -= Exiting;
        AppDomain.CurrentDomain.UnhandledException -= Unhandled;
        if (_worker != Thread.CurrentThread) _worker.Join(1500);
    }
}
