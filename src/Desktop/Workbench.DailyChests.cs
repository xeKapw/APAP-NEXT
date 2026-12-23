using Apap.Games.AzurPromilia;
using Apap.Plugins.DailyChests;
using Apap.Plugins.JapaneseClient;

namespace Apap.Desktop;

internal sealed partial class Workbench
{
    private sealed record ChestDisplay(string Map, string Id, string Title, Route? Segment = null,
        long RunId = 0, long TrailStart = 0);
    private volatile ChestDisplay? _chestDisplay;
    private volatile string _lastChestTarget = "";

    private AtlasInfo ResolveDiagnosticAtlas(RunView state)
    {
        string mapId = state.Plugin == DailyChestsActivity.Spec.Id && _chestDisplay is { } display
            ? display.Map
            : _runMaps.GetValueOrDefault(state.RouteId, "");
        if (!string.IsNullOrWhiteSpace(mapId) && GameLibrary.Supported(mapId))
        {
            try { return _library.AssetsFor(mapId).Atlas; }
            catch (Exception) { }
        }
        return _library.Atlas;
    }

    private void OnLogAdded(LogLine entry)
    {
        if (entry.Key is "dailyChests.target" or "dailyChests.handoff" or "dailyChests.result" &&
            !string.IsNullOrWhiteSpace(entry.Detail))
            _lastChestTarget = $"{entry.Key}: {entry.Detail}";

        if (_closed || _engine == null || _device == null) return;

        if (entry.Key == "dailyChests.sweepCenter")
        {
            var centerFrame = _device.Acquire();
            if (centerFrame == null) return;
            var centerState = _engine.View();
            double? centerSpeed = _flightSpeed.Estimate == null ? null : _flightSpeed.Effective(Environment.TickCount64);
            _diagnostics.QueueIncidentSnapshot("sweep_center", entry.Detail, centerFrame, centerState,
                ResolveDiagnosticAtlas(centerState), centerSpeed, isPendingSweepCenter: true, bypassThrottle: true);
            return;
        }

        if (entry.Key == "dailyChests.result" && entry.Detail.Contains(" sweep_empty ", StringComparison.Ordinal))
        {
            string summaryDetail = $"{entry.Key} {entry.Detail}".Trim();
            if (_diagnostics.TryCommitPendingSweepEmpty(summaryDetail)) return;
            var emptyFrame = _device.Acquire();
            if (emptyFrame == null) return;
            var emptyState = _engine.View();
            double? emptySpeed = _flightSpeed.Estimate == null ? null : _flightSpeed.Effective(Environment.TickCount64);
            _diagnostics.QueueIncidentSnapshot("sweep_empty", summaryDetail, emptyFrame, emptyState,
                ResolveDiagnosticAtlas(emptyState), emptySpeed, isSweepEmpty: true, bypassThrottle: true);
            return;
        }

        string? reason = entry.Key switch
        {
            "nav.regionPause" => "region_pause",
            "nav.reanchor" or "nav.flightLost" or "nav.stallDetected" => "nav_anomaly",
            "dailyChests.bossEscape" => "boss_escape",
            "dailyChests.result" when entry.Detail.Contains(" Review ", StringComparison.Ordinal) => "chest_review",
            _ => null
        };
        if (reason == null) return;

        var frame = _device.Acquire();
        if (frame == null) return;
        var state = _engine.View();
        double? speed = _flightSpeed.Estimate == null ? null : _flightSpeed.Effective(Environment.TickCount64);
        _diagnostics.QueueIncidentSnapshot(reason, $"{entry.Key} {entry.Detail}".Trim(), frame, state,
            ResolveDiagnosticAtlas(state), speed, isSweepEmpty: reason == "sweep_empty");
    }

    private object BuildDailyChestsDiagnosticSummary(RunView state, DeviceStatus device)
    {
        var now = DateTimeOffset.UtcNow;
        var cycle = _chestLedger.ResolveCycleDate(now);
        string[] completed;
        lock (_progress)
        {
            if (_loadedChestLedgerCycle != cycle) LoadChestLedger(cycle);
            completed = _chestLedger.CompletedChestIds(cycle).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        }
        var display = _chestDisplay;
        var (incidents, hasEmpty) = _diagnostics.IncidentStats();
        return new
        {
            cycleDate = cycle.ToString("yyyy-MM-dd"),
            mapId = display?.Map ?? _library.Atlas.Id,
            activeSegmentId = display?.Id ?? (state.Plugin == DailyChestsActivity.Spec.Id ? state.RouteId : ""),
            activeSegmentTitle = display?.Title ?? "",
            lastChestEvent = _lastChestTarget,
            completedCount = completed.Length,
            completedChestIds = completed,
            flightSpeed = _flightSpeed.Estimate == null ? (double?)null : Math.Round(_flightSpeed.Effective(Environment.TickCount64), 2),
            clientResolution = device.Width > 0 ? $"{device.Width}x{device.Height}" : "unknown",
            developerMode = _settings.Developer,
            inMemoryIncidentSnapshots = incidents,
            hasLastSweepEmptySnapshot = hasEmpty
        };
    }

    private string ChestTitle(DailyChestsFactory.Plan plan, PlannedChestSegment segment, int index)
    {
        string label = plan.Labels.GetValueOrDefault(segment.Route.Points[0].Position, segment.SegmentId);
        string title = $"{index + 1:D2} {label.Split('·')[0].Trim()}";
        return segment.TouchdownResetsByWaypointIndex == null ? title : title + " · " + _text("dailyChests.cave");
    }

    private Dictionary<string, string> ChestRuns(string mapId, DateOnly cycle)
    {
        var latest = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int page = 1; ; page++)
        {
            var history = _journal.History(page, 100, DailyChestsActivity.Spec.Id, ProgressProfile);
            foreach (var row in history.Items)
            {
                if (_chestLedger.ResolveCycleDate(row.Time) < cycle) return latest;
                if ((row.MapId == mapId || row.MapId.Length == 0) && row.RouteId.Length > 0 &&
                    _chestLedger.ResolveCycleDate(row.Time) == cycle)
                    latest.TryAdd(row.RouteId, row.Status);
            }
            if (page * 100 >= history.Total) return latest;
        }
    }

    private object DailyChestsPlan(JsonElement body)
    {
        string? requested = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("mapId", out var id)
            ? id.GetString() : null;
        string mapId = string.IsNullOrWhiteSpace(requested) ? _library.Atlas.Id : requested;
        var cycleDate = _chestLedger.ResolveCycleDate(DateTimeOffset.UtcNow);
        object Empty() => new { mapId, configured = false, cycleDate, segments = Array.Empty<object>() };
        if (!GameLibrary.Supported(mapId)) return Empty();
        DailyChestsFactory.Plan plan;
        try
        {
            var target = _library.AssetsFor(mapId);
            if (target.MapPath == null || target.NavMesh == null && !DailyChestsFactory.HasBakedStaticNav(target.Atlas.Id, _content, _root)) return Empty();
            plan = ReadChestPlan(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DataError or JsonException or KeyNotFoundException)
        {
            return Empty();
        }

        var runs = ChestRuns(mapId, cycleDate);
        lock (_progress)
        {
            if (_loadedChestLedgerCycle != cycleDate) LoadChestLedger(cycleDate);
            var segments = plan.Segments.Select((segment, index) =>
            {
                var points = segment.Route.Points.Select(p => p.Position).ToArray();
                var chests = segment.CheckpointsByWaypointIndex
                    .OrderBy(kv => kv.Key)
                    .Select(kv => new
                    {
                        x = kv.Value.ChestPosition.X,
                        y = kv.Value.ChestPosition.Y,
                        done = _chestLedger.IsCompletedForCycle(kv.Value.ChestId, cycleDate)
                    }).ToArray();
                double distanceMeters = 0;
                for (int i = 1; i < points.Length; i++) distanceMeters += points[i - 1].DistanceTo(points[i]);
                return new
                {
                    id = segment.SegmentId, title = ChestTitle(plan, segment, index), mapId,
                    chestCount = segment.CheckpointsByWaypointIndex.Count, waypointCount = points.Length,
                    distanceMeters, isCave = segment.TouchdownResetsByWaypointIndex != null,
                    status = _chestLedger.SegmentStatus(cycleDate, segment, runs.GetValueOrDefault(segment.SegmentId)),
                    points, chests
                };
            }).ToArray();
            return new { mapId, configured = true, cycleDate, segments };
        }
    }

    private DailyChestsFactory.Plan ReadChestPlan(GameAssets target)
    {
        var names = IsJapanese ? ReadJapaneseNames() : null;
        return DailyChestsFactory.ReadPlan(target.Atlas, target.NavMesh, _content, _root,
            names == null ? null : name => JapaneseClient.BossName(name, names), _settings.GameLocale);
    }

    private DailyChestsFactory.Plan PrepareChests(Job job, GameAssets target, DateOnly cycle)
    {
        _chestDisplay = null;
        lock (_progress)
        {
            LoadChestLedger(cycle);
            if (_loadedChestLedgerCycle != cycle && File.Exists(ChestLedgerFile(cycle)))
                throw new DataError("dailyChests.corruptLedger");
        }
        if (target.NavMesh == null && !DailyChestsFactory.HasBakedStaticNav(target.Atlas.Id, _content, _root) && !string.IsNullOrWhiteSpace(job.RouteId)) throw new DataError("atlas.required");
        var plan = ReadChestPlan(target);
        var selected = string.IsNullOrWhiteSpace(job.RouteId) ? null : DailyChestSelection.Find(plan.Segments, job.RouteId);
        if (!job.Resume)
        {
            lock (_progress)
            {
                if (selected == null) _chestLedger.ClearCycle(cycle);
                else _chestLedger.ClearChests(cycle, DailyChestSelection.ChestIds(selected));
                SaveChestLedger();
            }
        }
        string title = selected == null ? _text("task.dailyChests") :
            ChestTitle(plan, selected, plan.Segments.TakeWhile(s => s != selected).Count());
        _chestDisplay = new(target.Atlas.Id, job.RouteId, title);
        return plan;
    }
}
