using System.Text.Json;
using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Plugins.DailyChests;

public sealed record ChestCatalogEntry(
    string Id,
    int SourceId,
    string MapId,
    double WorldX,
    double HeightY,
    double WorldZ,
    double MapUnitX,
    double MapUnitY);

public sealed record TeleportAnchorConfig(
    string Name,
    double MapUnitX,
    double MapUnitY,
    double? ElevationMeters = null,
    double? LandingMapUnitX = null,
    double? LandingMapUnitY = null,
    string? BossName = null,
    string? BossLocale = null,
    double[][]? DepartureClearMapXY = null,
    double? DepartureLiftMeters = null)
{
    public double EffectiveLandingMapUnitX => LandingMapUnitX ?? MapUnitX;
    public double EffectiveLandingMapUnitY => LandingMapUnitY ?? MapUnitY;
}

public sealed record ChestWaypointOverride(
    string ChestId,
    double[]? ViewpointOverrideMapXY = null,
    double? ViewpointAltitudeAboveChestMeters = null,
    bool ForceApproach = false,
    ChestExitPolicy? ExitPolicy = null,
    double[][]? BeforeTransitMapXY = null,
    bool IsReviewFlagged = false,
    string ReviewReason = "",
    bool UnderCanopy = false,
    string[]? AvoidTeleports = null,
    string? AfterChestId = null,
    string? PreferredTeleport = null,
    bool SoloSegment = false,
    double[][]? LevelDepartureMapXY = null,
    bool DescendAtLastTransit = false,
    double[]? ExitClearMapXY = null,
    double TransitLiftMeters = 0,
    bool CapCruiseToViewpoint = false);

public sealed record BossAvoidZoneConfig(
    string Name,
    double MapUnitX,
    double MapUnitY,
    double ElevationMeters,
    double? RadiusMeters = null,
    double? ClearanceAboveMeters = null,
    double? ClearanceBelowMeters = null);

public sealed record CaveChainStepConfig(
    string ChestId,
    double[] ViewpointMapXY,
    double ViewpointAltitudeAboveChestMeters,
    double[][]? BeforeTransitMapXY = null);

public sealed record CaveChainConfig(
    string Id,
    double[] EntryMapXY,
    CaveChainStepConfig[] Steps,
    double? EntryElevationMeters = null,
    int TouchdownResetHoldMs = 1600,
    double TouchdownResetLiftMeters = 1.8);

public sealed record WalkKeyStepConfig(string Key, int DurationMs);

public sealed record WalkChainConfig(
    string Id,
    string TeleportName,
    string ChestId,
    WalkKeyStepConfig[] KeySteps,
    double[]? ViewpointMapXY = null);

public sealed record ChestMapPlanConfig(
    string MapId,
    string DisplayName,
    TeleportAnchorConfig[] Teleports,
    ChestCatalogEntry[] Chests,
    string[]? MustEndSegmentChestIds = null,
    ChestWaypointOverride[]? Overrides = null,
    string[]? ExcludedChestIds = null,
    BossAvoidZoneConfig[]? BossAvoidZones = null,
    CaveChainConfig[]? CaveChains = null,
    WalkChainConfig[]? WalkChains = null)
{
    internal ChestMapPlanConfig TranslateBosses(Func<string, string> translate, string locale) => this with
    {
        Teleports = [.. Teleports.Select(pin => pin is { BossLocale: "zh-CN", BossName: { } name }
            ? pin with { BossName = translate(name), BossLocale = locale } : pin)]
    };

    internal void ValidateCaves()
    {
        static bool ValidXY(double[]? xy) => xy is [var x, var y] && double.IsFinite(x) && double.IsFinite(y);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var available = Chests.Where(c => double.IsFinite(c.HeightY)).Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        available.ExceptWith(ExcludedChestIds ?? []);
        foreach (var cave in CaveChains ?? [])
        {
            if (cave == null || string.IsNullOrWhiteSpace(cave.Id) || !ids.Add(cave.Id) ||
                !ValidXY(cave.EntryMapXY) || cave.Steps is not { Length: > 0 } ||
                cave.EntryElevationMeters is { } z && !double.IsFinite(z) ||
                cave.TouchdownResetHoldMs is < 0 or > 4000 || !double.IsFinite(cave.TouchdownResetLiftMeters) ||
                cave.TouchdownResetLiftMeters is < 0.5 or > 5.0)
                throw new DataError("dailyChests.invalidCatalog");
            foreach (var step in cave.Steps)
            {
                if (step == null || string.IsNullOrWhiteSpace(step.ChestId) || !available.Remove(step.ChestId) ||
                    !ValidXY(step.ViewpointMapXY) || step.BeforeTransitMapXY?.Any(p => !ValidXY(p)) == true ||
                    !double.IsFinite(step.ViewpointAltitudeAboveChestMeters) ||
                    step.ViewpointAltitudeAboveChestMeters is < -2 or > 12)
                    throw new DataError("dailyChests.invalidCatalog");
            }
        }
        var tpNames = Teleports.Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var walk in WalkChains ?? [])
        {
            if (walk == null || string.IsNullOrWhiteSpace(walk.Id) || !ids.Add(walk.Id) ||
                string.IsNullOrWhiteSpace(walk.TeleportName) || !tpNames.Contains(walk.TeleportName) ||
                string.IsNullOrWhiteSpace(walk.ChestId) || !available.Remove(walk.ChestId) ||
                walk.KeySteps is not { Length: > 0 } ||
                (walk.ViewpointMapXY != null && !ValidXY(walk.ViewpointMapXY)))
                throw new DataError("dailyChests.invalidCatalog");
            foreach (var ks in walk.KeySteps)
            {
                if (ks == null || WalkApproachSpec.NormalizeBinding(ks.Key) == null || ks.DurationMs is < 100 or > 15000)
                    throw new DataError("dailyChests.invalidCatalog");
            }
        }
    }
}

/// <summary>Planner and Stop-mode vertical calibration options owned by DailyChests (scaled dynamically by FlightSpeed.Scale).</summary>
public sealed record ChestPlannerOptions(
    double ViewpointLeadMeters = 6.0,
    double DefaultViewpointAltitudeAboveChestMeters = 4.0,
    double SafeObstacleClearanceMeters = 3.0,
    double TakeoffInitialLiftMeters = 8.0,
    double HorizontalCruiseMetersPerSecond = 12.5,
    double AscendMetersPerSecond = 9.0,
    double DescendMetersPerSecond = 9.0,
    double AscendDeadSeconds = 0.06,
    double DescendDeadSeconds = 0.03,
    double TeleportOverheadSeconds = 10.5,
    double ClimbTimePenaltyMultiplier = 1.25,
    double DescendTimePenaltyMultiplier = 1.15,
    int MaxChestsPerSegment = 8,
    double MaxSegmentFlightMeters = 1200.0,
    double MaxDirectLegMeters = 380.0,
    double MinAltitudeCommandSeconds = 0.25,
    double MaxAltitudeCommandSeconds = FlightSpeed.MaxReferenceSeconds,
    double TakeoffWaypointRadiusMeters = 24.0,
    double ViewpointWaypointRadiusMeters = 2.0,
    double TransitWaypointRadiusMeters = 6.0,
    double ApproachRadiusMeters = 2.5,
    double MaxStaySeconds = 60.0,
    double SampleStepMeters = 2.0,
    double DefaultBossAvoidRadiusMeters = 24.0,
    double DefaultBossAvoidClearanceAboveMeters = 22.0,
    double DefaultBossAvoidClearanceBelowMeters = 22.0)
{
    public void Validate()
    {
        if (!double.IsFinite(ViewpointLeadMeters) || ViewpointLeadMeters is < 1.0 or > 25.0)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(DefaultViewpointAltitudeAboveChestMeters) || DefaultViewpointAltitudeAboveChestMeters is < 0.0 or > 10.0)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(SafeObstacleClearanceMeters) || SafeObstacleClearanceMeters is < 0.5 or > 30.0)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(TakeoffInitialLiftMeters) || TakeoffInitialLiftMeters is < 0.0 or > 20.0)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(HorizontalCruiseMetersPerSecond) || HorizontalCruiseMetersPerSecond <= 1.0)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(AscendMetersPerSecond) || AscendMetersPerSecond <= 0.5)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(DescendMetersPerSecond) || DescendMetersPerSecond <= 0.5)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(AscendDeadSeconds) || AscendDeadSeconds is < 0.0 or > 2.0)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(DescendDeadSeconds) || DescendDeadSeconds is < 0.0 or > 2.0)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(TeleportOverheadSeconds) || TeleportOverheadSeconds is < 0.0 or > 60.0)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(ClimbTimePenaltyMultiplier) || ClimbTimePenaltyMultiplier is < 0.5 or > 5.0)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(DescendTimePenaltyMultiplier) || DescendTimePenaltyMultiplier is < 0.5 or > 5.0)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (MaxChestsPerSegment is < 1 or > 32)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(MaxSegmentFlightMeters) || MaxSegmentFlightMeters <= 10.0)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(MaxDirectLegMeters) || MaxDirectLegMeters <= 10.0)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(MinAltitudeCommandSeconds) || MinAltitudeCommandSeconds < 0)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(MaxAltitudeCommandSeconds) || MaxAltitudeCommandSeconds is <= 0 or > FlightSpeed.MaxReferenceSeconds)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(MaxStaySeconds) || MaxStaySeconds is <= 0 or > 300.0)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(SampleStepMeters) || SampleStepMeters is < 0.5 or > 20.0)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(DefaultBossAvoidRadiusMeters) || DefaultBossAvoidRadiusMeters is < 0.0 or > 120.0)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(DefaultBossAvoidClearanceAboveMeters) || DefaultBossAvoidClearanceAboveMeters is < 0.0 or > 200.0)
            throw new DataError("dailyChests.invalidPlannerOptions");
        if (!double.IsFinite(DefaultBossAvoidClearanceBelowMeters) || DefaultBossAvoidClearanceBelowMeters is < 0.0 or > 200.0)
            throw new DataError("dailyChests.invalidPlannerOptions");
    }
}

public static class ChestCoordinateTransform
{
    private static readonly JsonSerializerOptions CaveJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        RespectRequiredConstructorParameters = true
    };

    public static string NormalizeMapId(string mapId) => (mapId ?? "").Trim().ToLowerInvariant() switch
    {
        "sprout_valley" or "sprout-valley" => "sprout-valley",
        "felis" => "felis",
        var other => other
    };

    /// <summary>
    /// Converts AutoPilot map-unit offset (mx, my) into APAP-NEXT top-left WorldPoint meters using dynamic AtlasInfo.
    /// </summary>
    public static WorldPoint MapUnitsToWorld(AtlasInfo atlas, double mapUnitX, double mapUnitY)
    {
        if (atlas.Width <= 0 || atlas.Height <= 0 || atlas.MetersPerPixel <= 0)
            throw new DataError("dailyChests.invalidAtlas");
        return new(
            (atlas.Width / 2.0 + mapUnitX) * atlas.MetersPerPixel,
            (atlas.Height / 2.0 - mapUnitY) * atlas.MetersPerPixel);
    }

    public static ChestCatalogEntry[] ParseChestsJson(string json, string? filterMapId = null)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new DataError("dailyChests.invalidCatalog");
        string? normalizedFilter = string.IsNullOrWhiteSpace(filterMapId) ? null : NormalizeMapId(filterMapId);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("points", out var pointsEl) || pointsEl.ValueKind != JsonValueKind.Array)
            throw new DataError("dailyChests.invalidCatalog");

        List<ChestCatalogEntry> list = [];
        foreach (var item in pointsEl.EnumerateArray())
        {
            string id = item.GetProperty("id").GetString() ?? "";
            int sourceId = item.GetProperty("source_id").GetInt32();
            string rawMap = item.GetProperty("map_id").GetString() ?? "";
            string normMap = NormalizeMapId(rawMap);
            if (normalizedFilter != null && normMap != normalizedFilter) continue;

            var xyz = item.GetProperty("xyz");
            var apXy = item.GetProperty("ap_xy");
            if (xyz.GetArrayLength() < 3 || apXy.GetArrayLength() < 2)
                throw new DataError("dailyChests.invalidCatalog");

            list.Add(new ChestCatalogEntry(
                id,
                sourceId,
                normMap,
                xyz[0].GetDouble(),
                xyz[1].GetDouble(),
                xyz[2].GetDouble(),
                apXy[0].GetDouble(),
                apXy[1].GetDouble()));
        }
        return [.. list];
    }

    public static TeleportAnchorConfig[] ParseTeleportsJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new DataError("dailyChests.invalidTeleports");
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("teleports", out var tps) || tps.ValueKind != JsonValueKind.Array)
            throw new DataError("dailyChests.invalidTeleports");

        List<TeleportAnchorConfig> list = [];
        int index = 0;
        foreach (var item in tps.EnumerateArray())
        {
            index++;
            double x = item.GetProperty("x").GetDouble();
            double y = item.GetProperty("y").GetDouble();
            list.Add(new TeleportAnchorConfig($"tp-{index:D2}", x, y));
        }
        return [.. list];
    }

    public static (ChestMapPlanConfig Config, ChestPlannerOptions Options) ParseMapPlanConfigJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new DataError("dailyChests.invalidCatalog");
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string mapId = NormalizeMapId(root.GetProperty("map_id").GetString() ?? "");
        if (string.IsNullOrWhiteSpace(mapId)) throw new DataError("dailyChests.invalidCatalog");
        string displayName = root.TryGetProperty("display_name", out var dn) ? (dn.GetString() ?? mapId) : mapId;

        var options = new ChestPlannerOptions();
        if (root.TryGetProperty("planner_defaults", out var pd) && pd.ValueKind == JsonValueKind.Object)
        {
            options = options with
            {
                ViewpointLeadMeters = pd.TryGetProperty("viewpoint_lead_meters", out var v1) ? v1.GetDouble() : options.ViewpointLeadMeters,
                DefaultViewpointAltitudeAboveChestMeters = pd.TryGetProperty("default_viewpoint_altitude_above_chest_meters", out var v2) ? v2.GetDouble() : options.DefaultViewpointAltitudeAboveChestMeters,
                SafeObstacleClearanceMeters = pd.TryGetProperty("safe_obstacle_clearance_meters", out var v3) ? v3.GetDouble() : options.SafeObstacleClearanceMeters,
                TakeoffInitialLiftMeters = pd.TryGetProperty("takeoff_initial_lift_meters", out var v3a) ? v3a.GetDouble() : options.TakeoffInitialLiftMeters,
                HorizontalCruiseMetersPerSecond = pd.TryGetProperty("horizontal_cruise_meters_per_second", out var v3b) ? v3b.GetDouble() : options.HorizontalCruiseMetersPerSecond,
                AscendMetersPerSecond = pd.TryGetProperty("ascend_meters_per_second", out var v4) ? v4.GetDouble() : options.AscendMetersPerSecond,
                DescendMetersPerSecond = pd.TryGetProperty("descend_meters_per_second", out var v5) ? v5.GetDouble() : options.DescendMetersPerSecond,
                AscendDeadSeconds = pd.TryGetProperty("ascend_dead_seconds", out var v5a) ? v5a.GetDouble() : options.AscendDeadSeconds,
                DescendDeadSeconds = pd.TryGetProperty("descend_dead_seconds", out var v5a2) ? v5a2.GetDouble() : options.DescendDeadSeconds,
                TeleportOverheadSeconds = pd.TryGetProperty("teleport_overhead_seconds", out var v5b) ? v5b.GetDouble() : options.TeleportOverheadSeconds,
                ClimbTimePenaltyMultiplier = pd.TryGetProperty("climb_time_penalty_multiplier", out var v5c) ? v5c.GetDouble() : options.ClimbTimePenaltyMultiplier,
                DescendTimePenaltyMultiplier = pd.TryGetProperty("descend_time_penalty_multiplier", out var v5d) ? v5d.GetDouble() : options.DescendTimePenaltyMultiplier,
                MaxChestsPerSegment = pd.TryGetProperty("max_chests_per_segment", out var v6) ? v6.GetInt32() : options.MaxChestsPerSegment,
                MaxSegmentFlightMeters = pd.TryGetProperty("max_segment_flight_meters", out var v7) ? v7.GetDouble() : options.MaxSegmentFlightMeters,
                MaxDirectLegMeters = pd.TryGetProperty("max_direct_leg_meters", out var v8) ? v8.GetDouble() : options.MaxDirectLegMeters,
                ViewpointWaypointRadiusMeters = pd.TryGetProperty("viewpoint_waypoint_radius_meters", out var v9) ? v9.GetDouble() : options.ViewpointWaypointRadiusMeters,
                MaxStaySeconds = pd.TryGetProperty("max_stay_seconds", out var v10) ? v10.GetDouble() : options.MaxStaySeconds,
                DefaultBossAvoidRadiusMeters = pd.TryGetProperty("default_boss_avoid_radius_meters", out var v11) ? v11.GetDouble() : options.DefaultBossAvoidRadiusMeters,
                DefaultBossAvoidClearanceAboveMeters = pd.TryGetProperty("default_boss_avoid_clearance_above_meters", out var v12) ? v12.GetDouble() : options.DefaultBossAvoidClearanceAboveMeters,
                DefaultBossAvoidClearanceBelowMeters = pd.TryGetProperty("default_boss_avoid_clearance_below_meters", out var v13) ? v13.GetDouble() : options.DefaultBossAvoidClearanceBelowMeters,
            };
            options.Validate();
        }

        List<TeleportAnchorConfig> teleports = [];
        foreach (var tp in root.GetProperty("teleports").EnumerateArray())
        {
            string name = tp.GetProperty("name").GetString() ?? $"tp-{teleports.Count + 1:D2}";
            double mx = tp.GetProperty("map_unit_x").GetDouble();
            double my = tp.GetProperty("map_unit_y").GetDouble();
            double? elev = tp.TryGetProperty("elevation_meters", out var ev) && ev.ValueKind == JsonValueKind.Number ? ev.GetDouble() : null;
            double? lmx = tp.TryGetProperty("landing_map_unit_x", out var lxe) && lxe.ValueKind == JsonValueKind.Number ? lxe.GetDouble() : null;
            double? lmy = tp.TryGetProperty("landing_map_unit_y", out var lye) && lye.ValueKind == JsonValueKind.Number ? lye.GetDouble() : null;
            if ((lmx == null || lmy == null) && tp.TryGetProperty("landing_map_xy", out var lxy) &&
                lxy.ValueKind == JsonValueKind.Array && lxy.GetArrayLength() >= 2)
            {
                lmx = lxy[0].GetDouble();
                lmy = lxy[1].GetDouble();
            }
            string? bossName = tp.TryGetProperty("boss_name", out var bn) && bn.ValueKind == JsonValueKind.String
                ? bn.GetString()?.Trim() : null;
            if (string.IsNullOrWhiteSpace(bossName)) bossName = null;
            string? bossLocale = tp.TryGetProperty("boss_locale", out var bl) && bl.ValueKind == JsonValueKind.String
                ? bl.GetString()?.Trim() : null;
            if (bossName != null && string.IsNullOrWhiteSpace(bossLocale)) bossLocale = "zh-CN";
            List<double[]> clearPts = [];
            if (tp.TryGetProperty("departure_clear_map_xy", out var dcEl) && dcEl.ValueKind == JsonValueKind.Array && dcEl.GetArrayLength() > 0)
            {
                if (dcEl[0].ValueKind == JsonValueKind.Number && dcEl.GetArrayLength() >= 2)
                    clearPts.Add([dcEl[0].GetDouble(), dcEl[1].GetDouble()]);
                else
                {
                    foreach (var pt in dcEl.EnumerateArray())
                        if (pt.ValueKind == JsonValueKind.Array && pt.GetArrayLength() >= 2)
                            clearPts.Add([pt[0].GetDouble(), pt[1].GetDouble()]);
                }
            }
            double? depLift = tp.TryGetProperty("departure_lift_meters", out var dlEl) && dlEl.ValueKind == JsonValueKind.Number ? dlEl.GetDouble() : null;
            teleports.Add(new TeleportAnchorConfig(name, mx, my, elev, lmx, lmy, bossName, bossLocale,
                clearPts.Count > 0 ? [.. clearPts] : null, depLift));
        }

        List<ChestCatalogEntry> chests = [];
        foreach (var ch in root.GetProperty("chests").EnumerateArray())
        {
            chests.Add(new ChestCatalogEntry(
                ch.GetProperty("id").GetString() ?? "",
                ch.GetProperty("source_id").GetInt32(),
                NormalizeMapId(ch.TryGetProperty("map_id", out var cm) ? (cm.GetString() ?? mapId) : mapId),
                ch.GetProperty("world_x").GetDouble(),
                ch.GetProperty("height_y").GetDouble(),
                ch.GetProperty("world_z").GetDouble(),
                ch.GetProperty("map_unit_x").GetDouble(),
                ch.GetProperty("map_unit_y").GetDouble()));
        }

        List<string> mustEnd = [];
        if (root.TryGetProperty("must_end_segment_chest_ids", out var me) && me.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in me.EnumerateArray())
            {
                string s = item.GetString() ?? "";
                if (!string.IsNullOrWhiteSpace(s)) mustEnd.Add(s);
            }
        }

        List<string> excluded = [];
        if (root.TryGetProperty("excluded_chest_ids", out var ex) && ex.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in ex.EnumerateArray())
            {
                string s = item.GetString() ?? "";
                if (!string.IsNullOrWhiteSpace(s)) excluded.Add(s);
            }
        }

        List<ChestWaypointOverride> overrides = [];
        if (root.TryGetProperty("overrides", out var ovs) && ovs.ValueKind == JsonValueKind.Array)
        {
            foreach (var ov in ovs.EnumerateArray())
            {
                string cid = ov.GetProperty("chest_id").GetString() ?? "";
                double[]? vp = null;
                if (ov.TryGetProperty("viewpoint_override_map_xy", out var vpEl) && vpEl.ValueKind == JsonValueKind.Array && vpEl.GetArrayLength() >= 2)
                    vp = [vpEl[0].GetDouble(), vpEl[1].GetDouble()];
                double? alt = ov.TryGetProperty("viewpoint_altitude_above_chest_meters", out var altEl) && altEl.ValueKind == JsonValueKind.Number ? altEl.GetDouble() : null;
                bool force = ov.TryGetProperty("force_approach", out var fEl) && fEl.ValueKind == JsonValueKind.True;
                ChestExitPolicy? exitPolicy = null;
                if (ov.TryGetProperty("exit_policy", out var epEl) && epEl.ValueKind == JsonValueKind.String &&
                    Enum.TryParse<ChestExitPolicy>(epEl.GetString(), ignoreCase: true, out var parsedPolicy))
                    exitPolicy = parsedPolicy;

                List<double[]> transits = [];
                if (ov.TryGetProperty("before_transit_map_xy", out var btEl) && btEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var pt in btEl.EnumerateArray())
                    {
                        if (pt.ValueKind == JsonValueKind.Array && pt.GetArrayLength() >= 2)
                            transits.Add([pt[0].GetDouble(), pt[1].GetDouble()]);
                    }
                }
                bool flagged = ov.TryGetProperty("is_review_flagged", out var flEl) && flEl.ValueKind == JsonValueKind.True;
                string reason = ov.TryGetProperty("review_reason", out var rrEl) ? (rrEl.GetString() ?? "") : "";
                bool underCanopy = ov.TryGetProperty("under_canopy", out var ucEl) && ucEl.ValueKind == JsonValueKind.True;
                List<string> avoidTps = [];
                if (ov.TryGetProperty("avoid_teleports", out var atEl) && atEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in atEl.EnumerateArray())
                    {
                        string s = item.GetString() ?? "";
                        if (!string.IsNullOrWhiteSpace(s)) avoidTps.Add(s);
                    }
                }
                string? afterChestId = ov.TryGetProperty("after_chest_id", out var acEl) && acEl.ValueKind == JsonValueKind.String
                    ? acEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(afterChestId)) afterChestId = null;
                string? prefTp = ov.TryGetProperty("preferred_teleport", out var ptEl) && ptEl.ValueKind == JsonValueKind.String
                    ? ptEl.GetString()?.Trim() : null;
                if (string.IsNullOrWhiteSpace(prefTp)) prefTp = null;
                bool solo = ov.TryGetProperty("solo_segment", out var slEl) && slEl.ValueKind == JsonValueKind.True;
                double[][]? levelDeparture = null;
                if (ov.TryGetProperty("level_departure_map_xy", out var level))
                {
                    levelDeparture = level.Deserialize<double[][]>();
                    if (!solo || prefTp == null || vp == null || transits.Count != 0 ||
                        levelDeparture is not { Length: > 0 } ||
                        levelDeparture.Any(p => p is not { Length: 2 } || !p.All(double.IsFinite)))
                        throw new DataError("dailyChests.invalidCatalog");
                }
                bool lateDrop = ov.TryGetProperty("descend_at_last_transit", out var drop) && drop.GetBoolean();
                if (lateDrop && (!underCanopy || transits.Count < 2 || vp == null))
                    throw new DataError("dailyChests.invalidCatalog");
                double[]? exitClear = null;
                if (ov.TryGetProperty("exit_clear_map_xy", out var clear))
                {
                    exitClear = clear.Deserialize<double[]>();
                    if (exitClear is not { Length: 2 } || !exitClear.All(double.IsFinite) ||
                        exitPolicy != ChestExitPolicy.InPlaceTakeoff)
                        throw new DataError("dailyChests.invalidCatalog");
                }
                double lift = ov.TryGetProperty("transit_lift_meters", out var liftEl) ? liftEl.GetDouble() : 0;
                if (!double.IsFinite(lift) || lift < 0 || (lift > 0 && (!underCanopy || transits.Count == 0)))
                    throw new DataError("dailyChests.invalidCatalog");
                bool capCruise = ov.TryGetProperty("cap_cruise_to_viewpoint", out var capEl) && capEl.ValueKind == JsonValueKind.True;
                overrides.Add(new ChestWaypointOverride(cid, vp, alt, force, exitPolicy, [.. transits], flagged, reason, underCanopy,
                    avoidTps.Count > 0 ? [.. avoidTps] : null, afterChestId, prefTp, solo, levelDeparture, lateDrop, exitClear, lift, capCruise));
            }
        }

        List<BossAvoidZoneConfig> bossZones = [];
        if (root.TryGetProperty("boss_avoid_zones", out var bzs) && bzs.ValueKind == JsonValueKind.Array)
        {
            foreach (var bz in bzs.EnumerateArray())
            {
                string bName = bz.TryGetProperty("name", out var bn) ? (bn.GetString() ?? $"boss-{bossZones.Count + 1:D2}") : $"boss-{bossZones.Count + 1:D2}";
                double bmx = bz.GetProperty("map_unit_x").GetDouble();
                double bmy = bz.GetProperty("map_unit_y").GetDouble();
                double bElev = bz.GetProperty("elevation_meters").GetDouble();
                double? bRad = bz.TryGetProperty("radius_meters", out var br) && br.ValueKind == JsonValueKind.Number ? br.GetDouble() : null;
                double? bAbove = bz.TryGetProperty("clearance_above_meters", out var ba) && ba.ValueKind == JsonValueKind.Number ? ba.GetDouble() : null;
                double? bBelow = bz.TryGetProperty("clearance_below_meters", out var bb) && bb.ValueKind == JsonValueKind.Number ? bb.GetDouble() : null;
                bossZones.Add(new BossAvoidZoneConfig(bName, bmx, bmy, bElev, bRad, bAbove, bBelow));
            }
        }

        CaveChainConfig[]? caves = null;
        if (root.TryGetProperty("cave_chains", out var chains))
        {
            try
            {
                caves = chains.Deserialize<CaveChainConfig[]>(CaveJson) ?? throw new DataError("dailyChests.invalidCatalog");
            }
            catch (JsonException) { throw new DataError("dailyChests.invalidCatalog"); }
        }
        WalkChainConfig[]? walks = null;
        if (root.TryGetProperty("walk_chains", out var wChains))
        {
            try
            {
                walks = wChains.Deserialize<WalkChainConfig[]>(CaveJson) ?? throw new DataError("dailyChests.invalidCatalog");
            }
            catch (JsonException) { throw new DataError("dailyChests.invalidCatalog"); }
        }
        var cfg = new ChestMapPlanConfig(mapId, displayName, [.. teleports], [.. chests], [.. mustEnd], [.. overrides], [.. excluded], [.. bossZones], caves, walks);
        cfg.ValidateCaves();
        return (cfg, options);
    }
}
