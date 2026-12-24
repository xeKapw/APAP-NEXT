using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Plugins.DailyChests;

public sealed partial class ChestRoutePlanner
{
    private PlannedChestSegment? BuildCaveSegment(
        ChestMapPlanConfig config, CaveChainConfig cave, AtlasInfo atlas, NavMeshPack? navMesh,
        List<ResolvedTeleport> teleports, List<ResolvedBossZone> bossZones, Func<string, bool> pending)
    {
        int last = Array.FindLastIndex(cave.Steps, s => pending(s.ChestId));
        if (last < 0) return null;

        WorldPoint World(double[] xy) => ChestCoordinateTransform.MapUnitsToWorld(atlas, xy[0], xy[1]);
        var entry = World(cave.EntryMapXY);
        double ground = Baked(atlas, navMesh)?.TryGetCaveEntryElevation(cave.Id, out double saved) == true
            ? saved : cave.EntryElevationMeters ??
            (navMesh?.TryGroundHeight(atlas, entry, out float g) == true && float.IsFinite(g)
                ? g : throw new DataError("dailyChests.invalidCatalog"));
        double currentZ = ground + cave.TouchdownResetLiftMeters;
        var reset = new CaveTouchdownResetSpec(cave.TouchdownResetHoldMs,
            (int)Math.Round(ComputeCaveAltitudeSeconds(cave.TouchdownResetLiftMeters) * 1000), currentZ);

        // Only the outdoor approach uses the terrain and boss-zone ceiling.
        var tp = teleports.MinBy(t => EstimateLeg3DCost(atlas, navMesh, t.Position, t.GroundAltitudeMeters,
            entry, currentZ, bossZones).TimeSeconds)!;
        var leg = EstimateLeg3DCost(atlas, navMesh, tp.Position,
            tp.GroundAltitudeMeters + _options.TakeoffInitialLiftMeters, entry, currentZ, bossZones);
        List<Waypoint> points =
        [
            new(tp.Position.X, tp.Position.Y, Kind: WaypointKind.Takeoff, Radius: _options.TakeoffWaypointRadiusMeters,
                Travel: Travel.Ground, Teleport: tp.TeleportPin, AltitudeSeconds: ComputeAltitudeSeconds(leg.ClimbMeters),
                AltitudeMode: AltitudeMode.Stop, BossName: tp.BossName, BossLocale: tp.BossLocale),
            new(entry.X, entry.Y, Kind: WaypointKind.Stop, Radius: _options.ViewpointWaypointRadiusMeters,
                Travel: Travel.Air, AltitudeSeconds: ComputeAltitudeSeconds(-leg.DescendMeters), AltitudeMode: AltitudeMode.Stop)
        ];
        var resets = new Dictionary<int, CaveTouchdownResetSpec> { [points.Count - 1] = reset };
        var checkpoints = new Dictionary<int, ChestCheckpointSpec>();
        var overrides = BuildOverrideMap(config);
        var catalog = config.Chests.ToDictionary(c => c.Id, StringComparer.Ordinal);

        for (int i = 0; i <= last; i++)
        {
            var step = cave.Steps[i];
            foreach (var xy in step.BeforeTransitMapXY ?? [])
            {
                var transit = World(xy);
                points.Add(new(transit.X, transit.Y, Kind: WaypointKind.Pass, Radius: _options.TransitWaypointRadiusMeters,
                    Travel: Travel.Air, AltitudeSeconds: 0, AltitudeMode: AltitudeMode.Stop));
            }

            // A completed viewpoint still carries its altitude change and protects the next turn.
            var chest = catalog[step.ChestId];
            var vp = World(step.ViewpointMapXY);
            double targetZ = chest.HeightY + step.ViewpointAltitudeAboveChestMeters;
            bool stop = pending(step.ChestId);
            int index = points.Count;
            points.Add(new(vp.X, vp.Y, Kind: stop ? WaypointKind.Stop : WaypointKind.Pass,
                Radius: _options.ViewpointWaypointRadiusMeters, Travel: Travel.Air,
                AltitudeSeconds: ComputeCaveAltitudeSeconds(targetZ - currentZ), AltitudeMode: AltitudeMode.Stop));
            currentZ = targetZ;
            if (!stop) continue;

            var pos = ChestCoordinateTransform.MapUnitsToWorld(atlas, chest.MapUnitX, chest.MapUnitY);
            overrides.TryGetValue(chest.Id, out var ov);
            checkpoints[index] = new ChestCheckpointSpec(index, $"{cave.Id}-vp-{chest.SourceId}",
                chest.Id, chest.SourceId, atlas.Id, new(pos.X, pos.Y, chest.HeightY), vp,
                step.ViewpointAltitudeAboveChestMeters, _options.ApproachRadiusMeters, _options.MaxStaySeconds,
                ov?.ForceApproach ?? false, i == last ? ChestExitPolicy.SegmentEndTeleport : ChestExitPolicy.InPlaceTakeoff,
                ov?.IsReviewFlagged ?? false, ov?.ReviewReason ?? "");
        }

        var route = new Route(cave.Id, cave.Id, atlas.Id, atlas.Version, 1, [.. points], Flight: true).Checked(atlas);
        return new PlannedChestSegment(cave.Id, route, checkpoints, resets);
    }

    private PlannedChestSegment? BuildWalkSegment(
        ChestMapPlanConfig config, WalkChainConfig walk, AtlasInfo atlas,
        List<ResolvedTeleport> teleports, Func<string, bool> pending)
    {
        if (!pending(walk.ChestId)) return null;
        var tp = teleports.FirstOrDefault(t => string.Equals(t.Name, walk.TeleportName, StringComparison.OrdinalIgnoreCase))
            ?? throw new DataError("dailyChests.invalidCatalog");
        var chest = config.Chests.FirstOrDefault(c => string.Equals(c.Id, walk.ChestId, StringComparison.Ordinal))
            ?? throw new DataError("dailyChests.invalidCatalog");
        var chestPos = ChestCoordinateTransform.MapUnitsToWorld(atlas, chest.MapUnitX, chest.MapUnitY);
        var vp = walk.ViewpointMapXY is [var vx, var vy]
            ? ChestCoordinateTransform.MapUnitsToWorld(atlas, vx, vy)
            : chestPos;
        var overrides = BuildOverrideMap(config);
        overrides.TryGetValue(chest.Id, out var ov);

        Waypoint[] points =
        [
            new(tp.Position.X, tp.Position.Y, Kind: WaypointKind.Takeoff, Radius: _options.TakeoffWaypointRadiusMeters,
                Travel: Travel.Ground, Teleport: tp.TeleportPin, AltitudeSeconds: 0, AltitudeMode: AltitudeMode.Stop,
                BossName: tp.BossName, BossLocale: tp.BossLocale),
            new(vp.X, vp.Y, Kind: WaypointKind.Stop, Radius: _options.ViewpointWaypointRadiusMeters,
                Travel: Travel.Ground, AltitudeSeconds: 0, AltitudeMode: AltitudeMode.Stop)
        ];
        var checkpoints = new Dictionary<int, ChestCheckpointSpec>
        {
            [1] = new(1, $"{walk.Id}-vp-{chest.SourceId}", chest.Id, chest.SourceId, atlas.Id,
                new(chestPos.X, chestPos.Y, chest.HeightY), vp, 0.0, _options.ApproachRadiusMeters,
                _options.MaxStaySeconds, ov?.ForceApproach ?? false, ChestExitPolicy.SegmentEndTeleport,
                ov?.IsReviewFlagged ?? false, ov?.ReviewReason ?? "")
        };
        var steps = walk.KeySteps
            .Select(s => new WalkKeyStep(WalkApproachSpec.NormalizeBinding(s.Key)!, s.DurationMs))
            .ToArray();
        var route = new Route(walk.Id, walk.Id, atlas.Id, atlas.Version, 1, points, Flight: false).Checked(atlas);
        return new PlannedChestSegment(walk.Id, route, checkpoints, WalkApproach: new WalkApproachSpec(steps));
    }

    // Preserve short calibrated motions inside the cave, including the lift from the entry floor.
    private double ComputeCaveAltitudeSeconds(double deltaMeters)
    {
        if (Math.Abs(deltaMeters) < 0.05) return 0;
        double seconds = ChestFlightMath.SecondsForDelta(deltaMeters, _options);
        double total = Math.Clamp(seconds, -_options.MaxAltitudeCommandSeconds, _options.MaxAltitudeCommandSeconds);
        return Math.Round(total, 2);
    }
}
