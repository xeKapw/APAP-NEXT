using System.Text.Json;
using System.Threading.Channels;
using Apap.Games.AzurPromilia;
using Apap.Plugins.DailyChests;
using System.Windows.Media.Imaging;

namespace Apap.Desktop;

internal sealed partial class Workbench
{
    private sealed record ShotResult(int Sequence, string? File, string? Error);
    private sealed record FeedbackMarkResult(int Sequence, string? File, bool Complete = true, string? Reason = null);
    private sealed record QuickCaptureItem(
        int Index,
        DateTimeOffset CapturedAt,
        Frame? Frame,
        RunView State,
        DeviceStatus Device,
        double? FlightSpeed,
        Settings Settings,
        RecentLog.Snapshot Snapshot,
        Task<Diagnostics.MarkResult>[] Marks,
        string MapId, object Packs, object? Chests);

    private sealed record AnomalyMarkItem(
        int Index,
        DateTimeOffset CapturedAt,
        DeviceStatus Device,
        Frame? Frame,
        RunView State,
        bool DeveloperMode,
        string MapId,
        TaskCompletionSource<Diagnostics.MarkResult> Result,
        string? Failure, long? CachedAge, bool CaptureOnDemand = false);

    private volatile ShotResult _shot = new(0, null, null);
    private volatile FeedbackMarkResult _feedbackMark = new(0, null, false);
    internal static string ExportsAt(string root) => Path.Combine(root, "records", "exports");
    private string ExportFolder => ExportsAt(_root);
    private int _savingShot;
    private int _quickCaptureIndex;
    private int _anomalyMarkIndex;
    private sealed record MarkContext(RunView State, string MapId, ChestDisplay? Chest);
    private volatile MarkContext? _lastMarkContext;
    private readonly CancellationTokenSource _shotStop = new();
    private readonly Channel<QuickCaptureItem> _quickCaptures = Channel.CreateBounded<QuickCaptureItem>(
        new BoundedChannelOptions(1) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest },
        // The latest boundary includes all preceding marks. Never queue an unbounded number of HD frames.
        superseded => superseded.Frame?.Dispose());
    private readonly Channel<AnomalyMarkItem> _anomalyMarks = Channel.CreateBounded<AnomalyMarkItem>(
        new BoundedChannelOptions(Diagnostics.MaxIncidentSnapshots) { SingleReader = true });
    private readonly Lock _markBoundary = new();
    private readonly Lock _manifestLock = new();
    private Task _quickCaptureWriter = Task.CompletedTask;
    private Task _anomalyMarkWriter = Task.CompletedTask;
    internal static string ScreenshotsAt(string root) => Path.Combine(root, "screenshots");
    private void CaptureBlockedFrame(RunContext run, Frame frame, AtlasInfo atlas)
    {
        var state = _engine.View(false, false);
        if (state.RunId == run.Id)
            _diagnostics.QueueBlockedFrame(frame, ResolveMark(state with { Live = run.Live with { Status = run.Live.Status switch
            {
                "session.waitBlack" => "session.blackTimeout",
                "session.waitPage" => "session.unknownTimeout",
                _ => "session.blocked"
            } } }).State,
                atlas, ShotFolder);
    }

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
        ReadMarkContext();
        _quickCaptureWriter = Task.Run(RunQuickCaptureWriterAsync);
        _anomalyMarkWriter = Task.Run(RunAnomalyMarkWriterAsync);
    }

    private void StopQuickCaptureWriter()
    {
        _quickCaptures.Writer.TryComplete();
        _anomalyMarks.Writer.TryComplete();
    }

    private void ScreenshotShortcut()
    {
        // The input thread only queues work. Encoding and disk I/O never delay key releases.
        ThreadPool.QueueUserWorkItem(_ => SaveScreenshot());
    }

    private void QuickCaptureShortcut() => Emergency(true);

    private MarkContext? ReadMarkContext(RunView? published = null)
    {
        if ((published ?? _engine.TryMarkView()) is not { } state) return null;
        if (published != null) state = state with { Queue = [], Measured = [] };
        return _lastMarkContext = ResolveMark(state);
    }

    private MarkContext ResolveMark(RunView state)
    {
        var chest = state.Plugin == DailyChestsActivity.Spec.Id &&
            _chestDisplay is { } display && display.Id == state.RouteId &&
            (display.RunId == 0 || display.RunId == state.RunId) ? display : null;
        var route = chest?.Segment?.Id ?? state.Live.ActiveLine ?? state.RouteId;
        if (route != state.RouteId) state = state with { RouteId = route };
        var map = chest?.Map ?? _runMaps.GetValueOrDefault(route,
            state.Live.Spatial?.MapId ?? (state.MapId.Length > 0 ? state.MapId : _library.Atlas.Id));
        return new(state, map, chest);
    }

    internal void MarkAnomaly()
    {
        if (_shotStop.IsCancellationRequested || !_settings.Developer) return;
        int index = Interlocked.Increment(ref _anomalyMarkIndex);
        var now = DateTimeOffset.Now;
        var current = _engine == null ? null : ReadMarkContext();
        var context = current ?? _lastMarkContext;
        if (context == null)
        {
            _log.Add("diagnostics.markFailed", $"backslash #{index} {now:O} context=unavailable reason=engineBusy");
            return;
        }
        var (state, map, _) = context;
        // Never pair a cached view with a frame from a potentially different run or window.
        var device = _device.Status;
        var live = current == null ? null : _device.Acquire();
        long? age = current == null ? Environment.TickCount64 - state.ViewedMs : null;
        bool captureOnDemand = live == null;
        string? failure = null;
        var after = live == null ? null : ReadMarkContext();
        if (live != null && (after == null || after.State.StartId != state.StartId || after.State.RunId != state.RunId ||
            after.State.Plugin != state.Plugin || after.State.RouteId != state.RouteId || after.MapId != map ||
            device.CaptureId != live.CaptureId || _device.Status.CaptureId != live.CaptureId))
        {
            live.Dispose();
            live = null;
            failure = after == null ? "engineBusy" : "contextChanged";
        }
        // Register the ticket before a subsequent F11. Encoding and formatting run off the input thread.
        bool entered = _markBoundary.TryEnter();
        try
        {
            if (!entered)
            {
                live?.Dispose();
                live = null;
                captureOnDemand = false;
                failure ??= "exportBusy";
            }
            var result = new TaskCompletionSource<Diagnostics.MarkResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_anomalyMarks.Writer.TryWrite(new(index, now, device, live, state,
                _settings.Developer, map, result, failure, age, captureOnDemand)))
            {
                if (entered) _diagnostics.RegisterMark(state.StartId, result.Task);
                return;
            }
        }
        finally { if (entered) _markBoundary.Exit(); }
        live?.Dispose();
        _log.Add("diagnostics.markFailed", $"{MarkDetail(index, now, state, map, device, age)} reason=queueFull {failure}");
    }

    private static string MarkDetail(int index, DateTimeOffset at, RunView state, string map, DeviceStatus device, long? cachedAge)
    {
        var progress = state.Live;
        var height = Diagnostics.HeightAtView(state, device.CaptureId);
        string source = cachedAge != null ? $"cached ageMs={cachedAge}" : "live";
        return $"backslash #{index} {at:O} context={source} start={state.StartId} run={state.RunId} plugin={state.Plugin} route={state.RouteId} map={map}" +
            $" state={state.State} round={state.Round} goal={progress.GoalIndex} status={progress.Status} page={progress.Page} overlay={progress.Overlay}" +
            $" pose={progress.Pose?.X},{progress.Pose?.Y} poseCapture={progress.PoseCapture} target={progress.Target?.X},{progress.Target?.Y}" +
            $" flying={progress.Flying} z={height?.Z} targetZ={height?.TargetZ} actionEndZ={height?.ActionEndZ} measuredZ={height?.MeasuredZ} device={device.State} deviceCapture={device.CaptureId}" +
            (state.Workflow is { } flow ? $" workflow={flow.Id} step={flow.Step}" : "");
    }

    private async Task RunAnomalyMarkWriterAsync()
    {
        var cancel = _shotStop.Token;
        await foreach (var item in _anomalyMarks.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            var captured = item.Frame;
            string? failure = item.Failure;
            if (captured == null && item.CaptureOnDemand)
            {
                try { captured = _device.CaptureOnce(_settings.Device, cancel); }
                catch (OperationCanceledException) { failure = "cancelled"; }
                catch (Exception ex) { failure = ex is DataError issue ? issue.Key : ex.GetType().Name; }
            }
            using var frame = captured;
            string detail = MarkDetail(item.Index, item.CapturedAt, item.State, item.MapId, item.Device, item.CachedAge);
            if (frame == null)
            {
                failure ??= "diagnostics.noFrame";
                item.Result.SetResult(new(item.Index, detail, null, failure));
                _log.Add("diagnostics.markFailed", $"{detail} reason={failure}");
                continue;
            }
            detail += $" capture={frame.CaptureId} frame={frame.Sequence}";
            try
            {
                var atlas = ResolveDiagnosticAtlas(item.MapId);
                var shot = Diagnostics.EncodeIncident("user_mark", "backslash", item.CapturedAt,
                    frame, item.State, atlas, Diagnostics.HeightAtView(item.State, frame.CaptureId)?.EffectivePanel);
                _log.Add("diagnostics.markSaved", detail);
                item.Result.SetResult(new(item.Index, detail, shot));
                if (item.DeveloperMode)
                {
                    try { WriteQuickCapture(item.Index, item.CapturedAt, item.State, frame, shot, "mark", cancel); }
                    catch (Exception ex) { _log.Add("diagnostics.captureCopyFailed", $"{detail} {ex.GetType().Name}"); }
                }
            }
            catch (Exception ex)
            {
                item.Result.TrySetResult(new(item.Index, detail, null, ex.GetType().Name));
                _log.Add("diagnostics.markFailed", $"{detail} reason={ex.GetType().Name}");
            }
        }
    }

    private void TriggerFeedbackCapture(DateTimeOffset now, RunView state, Frame? live, DeviceStatus device)
    {
        int index = Interlocked.Increment(ref _quickCaptureIndex);
        double? speed = _flightSpeed.Estimate == null ? null : _flightSpeed.Effective(Environment.TickCount64);
        RecentLog.Snapshot snapshot;
        Task<Diagnostics.MarkResult>[] marks;
        var actual = ResolveMark(state);
        lock (_markBoundary)
        {
            _log.Add("diagnostics.mark", $"{now:O} run={state.RunId} plugin={state.Plugin} route={actual.State.RouteId} goal={state.Live.GoalIndex}");
            snapshot = _log.MarkSession();
            marks = _diagnostics.Marks(state.StartId);
        }
        if (!_quickCaptures.Writer.TryWrite(new(index, now, live, actual.State, device, speed, _settings, snapshot, marks,
            actual.MapId, _library.Workshop.ActiveVersions(), BuildDailyChestsDiagnosticSummary(actual, device))))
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
                var marks = await Task.WhenAll(item.Marks).ConfigureAwait(false);
                ExportFeedback(item, marks);
            }
            catch (Exception ex)
            {
                NoteFault(ex, "F11");
                _feedbackMark = new(item.Index, null, false);
            }
            finally { item.Frame?.Dispose(); }
        }
    }

    private void ExportFeedback(QuickCaptureItem item, Diagnostics.MarkResult[] marks)
    {
        var stamp = item.CapturedAt.ToOffset(TimeSpan.FromHours(8)).ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture);
        var file = Path.Combine(Directory.CreateDirectory(ExportFolder).FullName, $"F11-{_log.SessionId}-{stamp}-{item.Index}.zip");
        string? reason = item.Frame == null ? "diagnostics.noFrame" : null;
        bool complete;
        try
        {
            var atlas = ResolveDiagnosticAtlas(item.MapId);
            Diagnostics.IncidentSnapshot? shot = null;
            if (item.Frame is { } frame)
            {
                try
                {
                    shot = Diagnostics.EncodeIncident("user_mark", "f11", item.CapturedAt,
                        frame, item.State, atlas, item.FlightSpeed);
                }
                catch (Exception ex)
                {
                    reason = "diagnostics.imageFailed";
                    _log.Add(reason, ex.GetType().Name);
                }
                if (item.Settings.Developer && shot != null)
                {
                    try { WriteQuickCapture(item, frame, shot, _shotStop.Token); }
                    catch (Exception ex) { _log.Add("diagnostics.captureCopyFailed", ex.GetType().Name); }
                }
            }
            else _log.Add("diagnostics.noFrame");
            complete = _diagnostics.Export(file, Diagnostics.MaxIncidentSnapshots, item.State, item.Settings, atlas, item.Device,
                VersionText, item.Packs, _text, item.Chests, item.CapturedAt, shot, item.Snapshot, reason, marks);
        }
        catch (Exception ex)
        {
            _log.Add("diagnostics.logOnly", ex.GetType().Name);
            complete = _diagnostics.WritePackage(file, item.Snapshot, zip =>
            {
                using var writer = new StreamWriter(zip.CreateEntry("status.txt").Open());
                writer.WriteLine($"[diagnostics.logOnly] {_text("diagnostics.logOnly")} ({ex.GetType().Name})");
                if (reason != null) writer.WriteLine($"[{reason}] {_text(reason)}");
                writer.WriteLine($"F11 {item.CapturedAt:O} start={item.State.StartId} run={item.State.RunId}");
                foreach (var mark in marks) writer.WriteLine($"{mark.Detail} error={mark.Error}");
            });
            reason = "diagnostics.logOnly";
        }
        _feedbackMark = new(item.Index, file, complete, reason);
        LogRetention.TrimExports(ExportFolder, _log.SessionId, file);
    }

    private void WriteQuickCapture(QuickCaptureItem item, Frame frame, Diagnostics.IncidentSnapshot shot, CancellationToken cancel) =>
        WriteQuickCapture(item.Index, item.CapturedAt, item.State, frame, shot, "f11", cancel);

    private void WriteQuickCapture(int index, DateTimeOffset capturedAt, RunView state, Frame frame, Diagnostics.IncidentSnapshot shot, string prefix, CancellationToken cancel)
    {
        string dayFolder = Path.Combine(QuickCaptureRoot, capturedAt.ToString("yyyy-MM-dd"));
        string file = $"{prefix}_{capturedAt:HHmmss_fff}_n{index:D4}_{frame.Width}x{frame.Height}.png";
        WriteScreenshotAs(dayFolder, file, frame, cancel);

        var live = state.Live;

        var record = new
        {
            index,
            file,
            capturedAt = capturedAt.ToString("O"),
            startId = state.StartId,
            runId = state.RunId,
            captureId = frame.CaptureId,
            frameSequence = frame.Sequence,
            width = frame.Width,
            height = frame.Height,
            heightObservation = shot.HeightObservation,
            plugin = state.Plugin,
            routeId = shot.RouteId,
            runState = state.State.ToString(),
            status = live.Status,
            goalIndex = live.GoalIndex,
            mapId = shot.MapId,
            page = live.Page,
            overlay = live.Overlay,
            poseWorldX = live.Pose?.X,
            poseWorldY = live.Pose?.Y,
            poseMapX = shot.PoseMapX,
            poseMapY = shot.PoseMapY,
            targetWorldX = live.Target?.X,
            targetWorldY = live.Target?.Y,
            targetMapX = shot.TargetMapX,
            targetMapY = shot.TargetMapY,
            headingDeg = live.HeadingDeg,
            cameraDeg = live.CameraDeg,
            mounted = live.Mounted,
            flying = live.Flying,
            confidence = live.Confidence
        };
        string line = JsonSerializer.Serialize(record) + Environment.NewLine;
        lock (_manifestLock) File.AppendAllText(Path.Combine(dayFolder, "manifest.jsonl"), line);

        string poseText = shot.PoseMapX.HasValue && shot.PoseMapY.HasValue ? $"({shot.PoseMapX:F1},{shot.PoseMapY:F1})" : "none";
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
        var data = Diagnostics.EncodePixels(frame, lossless: true);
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
