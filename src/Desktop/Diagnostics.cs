using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Apap.Core;
using Apap.Games.AzurPromilia;
using OpenCvSharp;

namespace Apap.Desktop;

internal sealed class Diagnostics(RecentLog log)
{
    private const int MaxIncidentSnapshots = 15;
    private const int MaxPreviewThumbs = 3;
    private const int HdJpegQuality = 85;
    private const long LogCaptureCooldownMs = 1500;

    internal sealed record IncidentSnapshot(
        string Reason,
        string Detail,
        DateTimeOffset CapturedAt,
        long FrameSequence,
        int Width,
        int Height,
        string Plugin,
        string RouteId,
        string MapId,
        string Status,
        string Page,
        string Overlay,
        WorldPoint? Pose,
        WorldPoint? Target,
        double? PoseMapX,
        double? PoseMapY,
        double? TargetMapX,
        double? TargetMapY,
        double? HeadingDeg,
        double? CameraDeg,
        bool Mounted,
        bool Flying,
        double? FlightSpeed,
        byte[] Jpeg);

    private readonly Lock _gate = new();
    private readonly Queue<byte[]> _thumbs = new(3);
    private readonly Queue<IncidentSnapshot> _incidents = new(MaxIncidentSnapshots);
    private readonly Dictionary<string, long> _lastReasonMs = new(StringComparer.Ordinal);
    private IncidentSnapshot? _pendingSweepCenter;
    private IncidentSnapshot? _lastSweepEmpty;
    private long _frameId = -1, _lastHdFrameId = -1, _lastPreview, _lastRun;

    public (int Incidents, bool HasSweepEmpty) IncidentStats()
    {
        lock (_gate) return (_incidents.Count, _lastSweepEmpty != null);
    }

    // Encode full-resolution 85% JPEG on a worker thread so hotkeys and control loops never block.
    // The caller transfers ownership of 'frame' and this method always disposes it.
    public void QueueIncidentSnapshot(string reason, string detail, Frame frame, RunView task, AtlasInfo atlas,
        double? flightSpeed, bool isSweepEmpty = false, bool bypassThrottle = false, bool isPendingSweepCenter = false)
    {
        long nowMs = Environment.TickCount64;
        if (!bypassThrottle)
        {
            lock (_gate)
            {
                if (frame.Sequence > 0 && frame.Sequence == _lastHdFrameId)
                {
                    frame.Dispose();
                    return;
                }
                if (_lastReasonMs.TryGetValue(reason, out long prev) && nowMs - prev < LogCaptureCooldownMs)
                {
                    frame.Dispose();
                    return;
                }
                _lastReasonMs[reason] = nowMs;
                if (frame.Sequence > 0) _lastHdFrameId = frame.Sequence;
            }
        }
        else
        {
            lock (_gate)
            {
                _lastReasonMs[reason] = nowMs;
                if (frame.Sequence > 0) _lastHdFrameId = frame.Sequence;
            }
        }

        var capturedAt = DateTimeOffset.Now;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                var snapshot = EncodeIncident(reason, detail, capturedAt, frame, task, atlas, flightSpeed);
                lock (_gate)
                {
                    if (isPendingSweepCenter)
                    {
                        _pendingSweepCenter = snapshot;
                    }
                    else if (isSweepEmpty)
                    {
                        _lastSweepEmpty = snapshot;
                    }
                    else
                    {
                        if (_incidents.Count >= MaxIncidentSnapshots) _incidents.Dequeue();
                        _incidents.Enqueue(snapshot);
                    }
                }
            }
            catch (Exception)
            {
                // Best-effort in-memory capture; never fault background diagnostics.
            }
            finally
            {
                frame.Dispose();
            }
        });
    }

    public IncidentSnapshot RecordIncidentFromFrame(string reason, string detail, DateTimeOffset capturedAt, Frame frame,
        RunView task, AtlasInfo atlas, double? flightSpeed)
    {
        var snapshot = EncodeIncident(reason, detail, capturedAt, frame, task, atlas, flightSpeed);
        lock (_gate)
        {
            _lastReasonMs[reason] = Environment.TickCount64;
            if (frame.Sequence > 0) _lastHdFrameId = frame.Sequence;
            if (_incidents.Count >= MaxIncidentSnapshots) _incidents.Dequeue();
            _incidents.Enqueue(snapshot);
            return snapshot;
        }
    }

    public bool TryCommitPendingSweepEmpty(string detail)
    {
        lock (_gate)
        {
            if (_pendingSweepCenter is not { } pending) return false;
            if ((DateTimeOffset.Now - pending.CapturedAt).TotalSeconds > 15) return false;
            _lastSweepEmpty = pending with { Reason = "sweep_empty", Detail = detail };
            _pendingSweepCenter = null;
            return true;
        }
    }

    private static IncidentSnapshot EncodeIncident(string reason, string detail, DateTimeOffset capturedAt,
        Frame frame, RunView task, AtlasInfo atlas, double? flightSpeed)
    {
        using var raw = Mat.FromPixelData(frame.Height, frame.Width, MatType.CV_8UC4, frame.Pixels, frame.Stride);
        using var bgr = new Mat();
        Cv2.CvtColor(raw, bgr, ColorConversionCodes.BGRA2BGR);
        var jpeg = bgr.ToBytes(".jpg", [new ImageEncodingParam(ImwriteFlags.JpegQuality, HdJpegQuality)]);

        var live = task.Live;
        double? poseMapX = live.Pose is { } p && atlas.MetersPerPixel > 0 ? Math.Round(p.X / atlas.MetersPerPixel - atlas.Width / 2.0, 2) : null;
        double? poseMapY = live.Pose is { } p2 && atlas.MetersPerPixel > 0 ? Math.Round(atlas.Height / 2.0 - p2.Y / atlas.MetersPerPixel, 2) : null;
        double? targetMapX = live.Target is { } t && atlas.MetersPerPixel > 0 ? Math.Round(t.X / atlas.MetersPerPixel - atlas.Width / 2.0, 2) : null;
        double? targetMapY = live.Target is { } t2 && atlas.MetersPerPixel > 0 ? Math.Round(atlas.Height / 2.0 - t2.Y / atlas.MetersPerPixel, 2) : null;

        return new IncidentSnapshot(
            reason, detail, capturedAt, frame.Sequence, frame.Width, frame.Height,
            task.Plugin, task.RouteId, atlas.Id, live.Status, live.Page, live.Overlay,
            live.Pose, live.Target, poseMapX, poseMapY, targetMapX, targetMapY,
            live.HeadingDeg, live.CameraDeg, live.Mounted, live.Flying, flightSpeed, jpeg);
    }

    public string? Preview(Frame? frame, long run, bool enabled, double fps)
    {
        if (_lastRun != run || !enabled)
        {
            lock (_gate) _thumbs.Clear();
            _frameId = -1;
            _lastRun = run;
        }
        if (!enabled || frame == null || _frameId == frame.Sequence) return null;
        bool busy = fps is > 0 and < 12 || Environment.TickCount64 - frame.CapturedMs > 350;
        if (Environment.TickCount64 - _lastPreview < (busy ? 1800 : 600)) return null;
        _lastPreview = Environment.TickCount64;
        using var raw = Mat.FromPixelData(frame.Height, frame.Width, MatType.CV_8UC4, frame.Pixels, frame.Stride);
        using var small = new Mat();
        int width = Math.Min(frame.Width, 480);
        Cv2.Resize(raw, small, new Size(width, Math.Max(1, width * frame.Height / frame.Width)), 0, 0, InterpolationFlags.Area);
        using var bgr = new Mat();
        Cv2.CvtColor(small, bgr, ColorConversionCodes.BGRA2BGR);
        var jpeg = bgr.ToBytes(".jpg", [new ImageEncodingParam(ImwriteFlags.JpegQuality, 80)]);
        _frameId = frame.Sequence;
        lock (_gate)
        {
            if (_thumbs.Count == 3) _thumbs.Dequeue();
            _thumbs.Enqueue(jpeg);
        }
        return "data:image/jpeg;base64," + Convert.ToBase64String(jpeg);
    }

    public bool WritePackage(string path, RecentLog.Snapshot snapshot, Action<ZipArchive>? attachments = null)
    {
        var end = snapshot.End.GetAwaiter().GetResult();
        bool complete = end.Missing == 0;
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                List<int> failed;
                using (var session = zip.CreateEntry("logs/session.log").Open())
                    failed = log.CopySession(session, end);
                complete &= failed.Count == 0;
                if (!complete)
                {
                    using var writer = new StreamWriter(zip.CreateEntry("logs/INCOMPLETE-recent.log").Open());
                    writer.WriteLine($"[diagnostics.incomplete] droppedLines={end.Missing} unreadableParts={string.Join(',', failed)}");
                    foreach (var line in snapshot.Recent) writer.WriteLine($"{line.Time:O} [{line.Key}] {line.Detail}");
                }
                attachments?.Invoke(zip);
            }
            File.Move(temp, path, true);
            log.Add(complete ? "storage.export" : "diagnostics.incomplete");
            return complete;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public bool Export(string path, int images, RunView task, Settings settings, AtlasInfo atlas,
        DeviceStatus device, string version, object packs, Func<string, string> text, object? dailyChests = null,
        DateTimeOffset? markedAt = null, IncidentSnapshot? markedFrame = null, RecentLog.Snapshot? snapshot = null)
    {
        snapshot ??= log.MarkSession();
        var lines = snapshot.Recent;
        int maxThumbs = Math.Clamp(images, 0, MaxPreviewThumbs);
        int maxIncidents = Math.Clamp(images, 0, MaxIncidentSnapshots);
        byte[][] thumbs;
        IncidentSnapshot[] incidents;
        IncidentSnapshot? sweepEmpty;
        lock (_gate)
        {
            thumbs = settings.ShowPreview && task.RunId == _lastRun
                ? _thumbs.TakeLast(maxThumbs).ToArray() : [];
            incidents = maxIncidents > 0 ? _incidents.TakeLast(maxIncidents).ToArray() : [];
            sweepEmpty = maxIncidents > 0 ? _lastSweepEmpty : null;
            if (markedFrame != null) incidents = [markedFrame];
        }
        var body = new
        {
            version, japaneseClient = settings.GameLocale == "ja-JP" ? Apap.Plugins.JapaneseClient.JapaneseClient.Version : null,
            log.SessionId, when = DateTimeOffset.Now, atlas, task.RunId, task.State, task.Plugin, task.RouteId,
            task.RouteName, task.GoalCount, task.Live, settings.GameLocale, settings.OcrEngine, settings.Device.Capture,
            settings.Device.Input, settings.MiniPixelsPerMeter, settings.MoveMetersPerSecond,
            settings.TurnPixelsPerDegree, settings.CalibrateFlight, settings.RejoinFlight,
            settings.SwitchParty, settings.SwitchSeconds, task.Round, task.Rounds, task.Workflow, task.MeasuredCount,
            task.Measured, markedAt, device, packs, lines
        };
        return WritePackage(path, snapshot, zip =>
            {
                var pretty = new JsonSerializerOptions(JsonFile.Options) { WriteIndented = true };
                using (var data = zip.CreateEntry("summary.json").Open())
                    JsonSerializer.Serialize(data, body, pretty);
                if (dailyChests != null)
                {
                    using var chestData = zip.CreateEntry("daily-chests-summary.json").Open();
                    JsonSerializer.Serialize(chestData, dailyChests, pretty);
                }
                using (var writer = new StreamWriter(zip.CreateEntry("status.txt").Open(), Encoding.UTF8))
                {
                    writer.WriteLine($"APAP NEXT {version} · {atlas.Id} {atlas.Version}");
                    string label = task.RouteId == "" ? text(task.RouteName) : task.RouteName;
                    writer.WriteLine($"{label} {task.Live.GoalIndex}/{task.GoalCount}");
                    writer.WriteLine($"{text(task.Live.Page)} {text(task.Live.Overlay)} {text(task.Live.Status)}");
                    foreach (var line in lines) writer.WriteLine($"{line.Time:HH:mm:ss.fff}  {text(line.Key)}  {line.Detail}");
                }
                for (int i = 0; i < thumbs.Length; i++)
                {
                    using var dest = zip.CreateEntry($"preview-{i + 1}.jpg", CompressionLevel.NoCompression).Open();
                    dest.Write(thumbs[i]);
                }
                if (incidents.Length > 0 || sweepEmpty != null)
                {
                    var manifest = new List<object>(incidents.Length + 1);
                    for (int i = 0; i < incidents.Length; i++)
                    {
                        var snap = incidents[i];
                        string entryName = $"snapshots/hd-{i + 1:D2}-{snap.Reason}.jpg";
                        using var dest = zip.CreateEntry(entryName, CompressionLevel.NoCompression).Open();
                        dest.Write(snap.Jpeg);
                        manifest.Add(ToManifestEntry(entryName, snap));
                    }
                    if (sweepEmpty != null)
                    {
                        const string entryName = "snapshots/hd-last-sweep-empty.jpg";
                        using var dest = zip.CreateEntry(entryName, CompressionLevel.NoCompression).Open();
                        dest.Write(sweepEmpty.Jpeg);
                        manifest.Add(ToManifestEntry(entryName, sweepEmpty));
                    }
                    using var mStream = zip.CreateEntry("snapshots/hd-manifest.json").Open();
                    JsonSerializer.Serialize(mStream, manifest, pretty);
                }
            });
    }

    private static object ToManifestEntry(string file, IncidentSnapshot s) => new
    {
        file,
        reason = s.Reason,
        detail = s.Detail,
        capturedAt = s.CapturedAt.ToString("O"),
        frameSequence = s.FrameSequence,
        width = s.Width,
        height = s.Height,
        bytes = s.Jpeg.Length,
        plugin = s.Plugin,
        routeId = s.RouteId,
        mapId = s.MapId,
        status = s.Status,
        page = s.Page,
        overlay = s.Overlay,
        poseWorldX = s.Pose?.X,
        poseWorldY = s.Pose?.Y,
        poseMapX = s.PoseMapX,
        poseMapY = s.PoseMapY,
        targetWorldX = s.Target?.X,
        targetWorldY = s.Target?.Y,
        targetMapX = s.TargetMapX,
        targetMapY = s.TargetMapY,
        headingDeg = s.HeadingDeg,
        cameraDeg = s.CameraDeg,
        mounted = s.Mounted,
        flying = s.Flying,
        flightSpeed = s.FlightSpeed
    };
}
