using System.Text.Json;
using System.Threading.Channels;
using Apap.Games.AzurPromilia;
using OpenCvSharp;
using System.Windows.Media.Imaging;

namespace Apap.Desktop;

internal sealed partial class Workbench
{
    private sealed record ShotResult(int Sequence, string? File, string? Error);
    private sealed record FeedbackMarkResult(int Sequence, string? File, bool HasImage, bool Complete = true);
    private sealed record QuickCaptureItem(
        int Index,
        DateTimeOffset CapturedAt,
        Frame? Frame,
        RunView State,
        DeviceStatus Device,
        double? FlightSpeed,
        Settings Settings,
        RecentLog.Snapshot Snapshot);

    private volatile ShotResult _shot = new(0, null, null);
    private volatile FeedbackMarkResult _feedbackMark = new(0, null, false);
    internal static string ExportsAt(string root) => Path.Combine(root, "records", "exports");
    private string ExportFolder => ExportsAt(_root);
    private int _savingShot;
    private int _quickCaptureIndex;
    private readonly CancellationTokenSource _shotStop = new();
    private readonly Channel<QuickCaptureItem> _quickCaptures = Channel.CreateBounded<QuickCaptureItem>(
        new BoundedChannelOptions(1) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest },
        // The latest boundary includes all preceding marks. Never queue an unbounded number of HD frames.
        superseded => superseded.Frame?.Dispose());
    private Task _quickCaptureWriter = Task.CompletedTask;
    internal static string ScreenshotsAt(string root) => Path.Combine(root, "screenshots");
    private string ShotFolder => ScreenshotsAt(_root);
    private string QuickCaptureRoot => ResolveQuickCaptureRoot();

    private string ResolveQuickCaptureRoot()
    {
        string? envDir = Environment.GetEnvironmentVariable("APAP_CAPTURE_DIR");
        if (!string.IsNullOrWhiteSpace(envDir)) return envDir;

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int depth = 0; depth < 10 && dir != null; depth++, dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "StarPilot", "captures");
            if (Directory.Exists(candidate))
                return Path.Combine(candidate, "f11_daily_chests");
        }
        return Path.Combine(_root, "daily-chests", "captures");
    }

    private void StartQuickCaptureWriter()
    {
        _quickCaptureWriter = Task.Run(RunQuickCaptureWriterAsync);
    }

    private void StopQuickCaptureWriter()
    {
        _quickCaptures.Writer.TryComplete();
    }

    private void ScreenshotShortcut()
    {
        // The input thread only queues work. Encoding and disk I/O never delay key releases.
        ThreadPool.QueueUserWorkItem(_ => SaveScreenshot());
    }

    private void QuickCaptureShortcut() => Emergency(true);

    private void TriggerFeedbackCapture(DateTimeOffset now, RunView state, Frame? live, DeviceStatus device)
    {
        int index = Interlocked.Increment(ref _quickCaptureIndex);
        double? speed = _flightSpeed.Estimate == null ? null : _flightSpeed.Effective(Environment.TickCount64);
        _log.Add("diagnostics.mark", $"{now:O} run={state.RunId} plugin={state.Plugin} goal={state.Live.GoalIndex}");
        if (!_quickCaptures.Writer.TryWrite(new(index, now, live, state, device, speed, _settings, _log.MarkSession())))
        {
            live?.Dispose();
            _feedbackMark = new(index, null, false);
        }
    }

    private async Task RunQuickCaptureWriterAsync()
    {
        await foreach (var item in _quickCaptures.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                await item.Snapshot.End.ConfigureAwait(false);
                ExportFeedback(item);
            }
            catch (Exception ex)
            {
                _log.Add("diagnostics.exportFailed", ex.GetType().Name);
                _feedbackMark = new(item.Index, null, false);
            }
            finally { item.Frame?.Dispose(); }
        }
    }

    private void ExportFeedback(QuickCaptureItem item)
    {
        var stamp = item.CapturedAt.ToOffset(TimeSpan.FromHours(8)).ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture);
        var file = Path.Combine(Directory.CreateDirectory(ExportFolder).FullName, $"F11-{_log.SessionId}-{stamp}-{item.Index}.zip");
        try { WriteFeedbackPackage(item, file); }
        catch (Exception ex)
        {
            _log.Add("diagnostics.logOnly", ex.GetType().Name);
            bool complete = _diagnostics.WritePackage(file, item.Snapshot);
            _feedbackMark = new(item.Index, file, false, complete);
        }
    }

    private void WriteFeedbackPackage(QuickCaptureItem item, string file)
    {
        var atlas = ResolveDiagnosticAtlas(item.State);
        Diagnostics.IncidentSnapshot? shot = null;
        try
        {
            if (item.Frame is { } frame)
            {
                shot = _diagnostics.RecordIncidentFromFrame("user_mark", "f11", item.CapturedAt,
                    frame, item.State, atlas, item.FlightSpeed);
                if (item.Settings.Developer) WriteQuickCapture(item, frame, atlas, _shotStop.Token);
            }
        }
        catch (Exception ex)
        {
            _log.Add("diagnostics.imageFailed", ex.GetType().Name);
        }
        var chest = item.State.Plugin == Apap.Plugins.DailyChests.DailyChestsActivity.Spec.Id
            ? BuildDailyChestsDiagnosticSummary(item.State, item.Device) : null;
        var packs = _library.Workshop.Items().Where(i => i.Active != "").Select(i => new { i.Id, i.Active }).ToArray();
        bool complete = _diagnostics.Export(file, 0, item.State, item.Settings, atlas, item.Device, VersionText, packs,
            _text, chest, item.CapturedAt, shot, item.Snapshot);
        _feedbackMark = new(item.Index, file, shot != null, complete);
    }

    private void WriteQuickCapture(QuickCaptureItem item, Frame frame, AtlasInfo atlas, CancellationToken cancel)
    {
        string dayFolder = Path.Combine(QuickCaptureRoot, item.CapturedAt.ToString("yyyy-MM-dd"));
        string file = $"f11_{item.CapturedAt:HHmmss_fff}_n{item.Index:D4}_{frame.Width}x{frame.Height}.png";
        WriteScreenshotAs(dayFolder, file, frame, cancel);

        var live = item.State.Live;
        double? poseMapX = live.Pose is { } p && atlas.MetersPerPixel > 0 ? Math.Round(p.X / atlas.MetersPerPixel - atlas.Width / 2.0, 2) : null;
        double? poseMapY = live.Pose is { } p2 && atlas.MetersPerPixel > 0 ? Math.Round(atlas.Height / 2.0 - p2.Y / atlas.MetersPerPixel, 2) : null;
        double? targetMapX = live.Target is { } t && atlas.MetersPerPixel > 0 ? Math.Round(t.X / atlas.MetersPerPixel - atlas.Width / 2.0, 2) : null;
        double? targetMapY = live.Target is { } t2 && atlas.MetersPerPixel > 0 ? Math.Round(atlas.Height / 2.0 - t2.Y / atlas.MetersPerPixel, 2) : null;

        var record = new
        {
            index = item.Index,
            file,
            capturedAt = item.CapturedAt.ToString("O"),
            frameSequence = frame.Sequence,
            width = frame.Width,
            height = frame.Height,
            plugin = item.State.Plugin,
            runState = item.State.State.ToString(),
            status = live.Status,
            goalIndex = live.GoalIndex,
            mapId = atlas.Id,
            page = live.Page,
            overlay = live.Overlay,
            poseWorldX = live.Pose?.X,
            poseWorldY = live.Pose?.Y,
            poseMapX,
            poseMapY,
            targetWorldX = live.Target?.X,
            targetWorldY = live.Target?.Y,
            targetMapX,
            targetMapY,
            headingDeg = live.HeadingDeg,
            cameraDeg = live.CameraDeg,
            mounted = live.Mounted,
            flying = live.Flying,
            confidence = live.Confidence
        };
        string line = JsonSerializer.Serialize(record) + Environment.NewLine;
        File.AppendAllText(Path.Combine(dayFolder, "manifest.jsonl"), line);

        string poseText = poseMapX.HasValue && poseMapY.HasValue ? $"({poseMapX:F1},{poseMapY:F1})" : "none";
        string camText = live.CameraDeg is { } cam ? $"{cam:F0}" : "null";
        _log.Add("dailyChests.capture", $"{file} mapXY={poseText} cam={camText} fly={live.Flying} status={live.Status}");
    }

    private bool SaveScreenshot()
    {
        if (Interlocked.Exchange(ref _savingShot, 1) != 0) return false;
        try
        {
            var cancel = _shotStop.Token;
            cancel.ThrowIfCancellationRequested();
            using var frame = _device.CaptureOnce(_settings.Device, cancel);
            string name = WriteScreenshot(ShotFolder, frame, cancel);
            _shot = new(_shot.Sequence + 1, name, null);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception error)
        {
            string key = error switch
            {
                DataError issue => issue.Key,
                UnauthorizedAccessException => "storage.access",
                _ => "shot.failed"
            };
            _shot = new(_shot.Sequence + 1, _shot.File, key);
            return false;
        }
        finally { Volatile.Write(ref _savingShot, 0); }
    }

    // Keep the original client origin, including any in-game letterboxing used for calibration.
    internal static string WriteScreenshot(string folder, Frame frame, CancellationToken cancel)
    {
        string name = $"APAP_{DateTime.Now:yyyyMMdd_HHmmss_fff}_{frame.Width}x{frame.Height}.png";
        return WriteScreenshotAs(folder, name, frame, cancel);
    }

    private static string WriteScreenshotAs(string folder, string name, Frame frame, CancellationToken cancel)
    {
        using var raw = Mat.FromPixelData(frame.Height, frame.Width, MatType.CV_8UC4, frame.Pixels, frame.Stride);
        using var image = new Mat();
        Cv2.CvtColor(raw, image, ColorConversionCodes.BGRA2BGR);
        var data = image.ToBytes(".png", [new ImageEncodingParam(ImwriteFlags.PngCompression, 1)]);
        cancel.ThrowIfCancellationRequested();
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, name);
        string temp = Path.Combine(folder, Path.GetRandomFileName());
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.Write(data);
            File.Move(temp, path);
        }
        finally { File.Delete(temp); }
        return name;
    }

    private async Task<object> CopyScreenshot(CancellationToken cancel)
    {
        var file = _shot.File ?? throw new DataError("shot.gone");
        if (_child) return file; // The main desktop owns the clipboard.
        return await CopyScreenshot(_root, file, cancel).ConfigureAwait(false);
    }

    internal static async Task<bool> CopyScreenshot(string root, string file, CancellationToken cancel)
    {
        string path = Path.Combine(ScreenshotsAt(root), file);
        if (!File.Exists(path)) throw new DataError("shot.gone");
        using var stream = File.OpenRead(path);
        var bitmap = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        bitmap.Freeze();
        try
        {
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(
                () => System.Windows.Clipboard.SetImage(bitmap), System.Windows.Threading.DispatcherPriority.Normal, cancel);
            return true;
        }
        catch (System.Runtime.InteropServices.ExternalException) { throw new DataError("shot.clipboard"); }
    }
}
