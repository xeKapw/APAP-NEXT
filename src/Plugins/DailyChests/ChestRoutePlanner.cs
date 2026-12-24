using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Plugins.DailyChests;

/// <summary>
/// 3D obstacle time-cost chest route planner:
/// - Compares true 3D direct flight time (horizontal + obstacle climb/descend penalties) against
///   teleport overhead + best-teleport 3D flight time (flat +100~120m flies direct; tall obstacles trigger teleport).
/// - Defers SegmentEndTeleport chests until the tail of each segment so indoor/one-way spots exit cleanly via teleport.
/// - Anchors viewpoint altitude to chest elevation (chest_y + 3..5m, never ground + 3..5m).
/// </summary>
public sealed partial class ChestRoutePlanner : IChestRoutePlanner
{
    private readonly Dictionary<string, ChestMapPlanConfig> _maps;
    private readonly ChestPlannerOptions _options;

    public ChestRoutePlanner(IEnumerable<ChestMapPlanConfig> mapConfigs, ChestPlannerOptions? options = null)
    {
        _options = options ?? new ChestPlannerOptions();
        _options.Validate();
        _maps = new Dictionary<string, ChestMapPlanConfig>(StringComparer.OrdinalIgnoreCase);
        foreach (var cfg in mapConfigs)
        {
            cfg.ValidateCaves();
            string key = ChestCoordinateTransform.NormalizeMapId(cfg.MapId);
            _maps[key] = cfg;
        }
    }

    public IReadOnlyList<PlannedChestSegment> BuildSegments(
        string mapId,
        AtlasInfo atlas,
        NavMeshPack? navMesh,
        IReadOnlyCollection<string> completedChestIds)
    {
        string key = ChestCoordinateTransform.NormalizeMapId(mapId);
        if (!_maps.TryGetValue(key, out var config))
            throw new DataError("dailyChests.mapNotConfigured");
        if (config.Teleports.Length == 0)
            throw new DataError("dailyChests.noTeleports");

        var completed = new HashSet<string>(completedChestIds, StringComparer.Ordinal);
        var bossZones = ResolveBossZones(config.BossAvoidZones, atlas);
        var nodes = ResolveActiveNodes(config, atlas, navMesh, completed, bossZones);
        if (nodes.Count == 0 && config.CaveChains is not { Length: > 0 } && config.WalkChains is not { Length: > 0 }) return [];

        var teleports = ResolveTeleports(config.Teleports, atlas, navMesh);
        var bestTpMap = ComputeBestTeleportCosts(nodes, teleports, atlas, navMesh, bossZones);
        var buckets = BuildCostDrivenSegments(nodes, teleports, bestTpMap, atlas, navMesh, bossZones);

        List<PlannedChestSegment> segments = [];
        int segNo = 0;
        foreach (var bucket in buckets)
        {
            if (bucket.Chests.Count == 0) continue;
            var ordered = OrderBucketWithTerminalConstraint(bucket.Teleport, bucket.Chests, atlas, navMesh, bossZones);
            foreach (var sub in SplitExpensiveLegs(bucket.Teleport, ordered, bestTpMap, atlas, navMesh, bossZones))
            {
                segNo++;
                segments.Add(BuildSegmentFromOrderedChests(
                    segmentId: $"{key}-seg-{segNo:D2}",
                    mapId: atlas.Id,
                    atlas: atlas,
                    navMesh: navMesh,
                    teleport: sub.Teleport,
                    orderedChests: sub.Chests,
                    bossZones: bossZones));
            }
        }
        foreach (var cave in config.CaveChains ?? [])
            if (BuildCaveSegment(config, cave, atlas, navMesh, teleports, bossZones, id => !completed.Contains(id)) is { } seg)
                segments.Add(seg);
        foreach (var walk in config.WalkChains ?? [])
            if (BuildWalkSegment(config, walk, atlas, teleports, id => !completed.Contains(id)) is { } wSeg)
                segments.Add(wSeg);
        return segments;
    }

    public PlannedChestSegment? BuildRecoverySegment(
        string mapId,
        AtlasInfo atlas,
        NavMeshPack? navMesh,
        WorldPoint teleportAnchor,
        IReadOnlyCollection<string> remainingChestIds)
    {
        string key = ChestCoordinateTransform.NormalizeMapId(mapId);
        if (!_maps.TryGetValue(key, out var config)) return null;

        var remainingSet = new HashSet<string>(remainingChestIds, StringComparer.Ordinal);
        if (remainingSet.Count == 0) return null;

        var overrides = BuildOverrideMap(config);
        var mustEnd = new HashSet<string>(config.MustEndSegmentChestIds ?? [], StringComparer.Ordinal);
        var excluded = new HashSet<string>(config.ExcludedChestIds ?? [], StringComparer.Ordinal);
        var bossZones = ResolveBossZones(config.BossAvoidZones, atlas);
        var teleports = ResolveTeleports(config.Teleports, atlas, navMesh);
        var matchedAnchor = teleports.Find(tp =>
            tp.TeleportPin.DistanceTo(teleportAnchor) < 1.0 || tp.Position.DistanceTo(teleportAnchor) < 1.0);
        foreach (var cave in config.CaveChains ?? [])
        {
            if (!cave.Steps.Any(s => remainingSet.Contains(s.ChestId))) continue;
            var anchor = matchedAnchor
                ?? new ResolvedTeleport("tp-recovery", teleportAnchor, teleportAnchor,
                    ChestTerrainSampler.SampleTerrainAltitude(atlas, navMesh, teleportAnchor, 0));
            return BuildCaveSegment(config, cave, atlas, navMesh, [anchor], bossZones, remainingSet.Contains);
        }
        List<ResolvedChestNode> candidates = [];
        foreach (var entry in config.Chests)
        {
            if (!remainingSet.Contains(entry.Id) || excluded.Contains(entry.Id)) continue;
            candidates.Add(ResolveNode(entry, atlas, navMesh, overrides, mustEnd, bossZones));
        }
        if (candidates.Count == 0) return null;

        var recoveryTp = matchedAnchor ?? new ResolvedTeleport(
            "tp-recovery",
            teleportAnchor,
            teleportAnchor,
            ChestTerrainSampler.SampleTerrainAltitude(atlas, navMesh, teleportAnchor, candidates[0].ChestPosition.Z));

        var bestTpTime = ComputeBestTeleportCosts(candidates, teleports.Count > 0 ? teleports : [recoveryTp], atlas, navMesh, bossZones);
        var selected = GrowSegmentFromTeleport(recoveryTp, candidates, bestTpTime, atlas, navMesh, bossZones);
        if (selected.Count == 0) return null;

        var ordered = OrderBucketWithTerminalConstraint(recoveryTp, selected, atlas, navMesh, bossZones);
        return BuildSegmentFromOrderedChests(
            segmentId: $"{key}-recovery-{ordered[0].Entry.SourceId}",
            mapId: atlas.Id,
            atlas: atlas,
            navMesh: navMesh,
            teleport: recoveryTp,
            orderedChests: ordered,
            bossZones: bossZones);
    }

    private Dictionary<string, ChestWaypointOverride> BuildOverrideMap(ChestMapPlanConfig config)
    {
        var map = new Dictionary<string, ChestWaypointOverride>(StringComparer.Ordinal);
        foreach (var ov in config.Overrides ?? [])
            map[ov.ChestId] = ov;
        return map;
    }

    private List<ResolvedBossZone> ResolveBossZones(BossAvoidZoneConfig[]? configs, AtlasInfo atlas)
    {
        List<ResolvedBossZone> zones = [];
        foreach (var bz in configs ?? [])
        {
            var pos = ChestCoordinateTransform.MapUnitsToWorld(atlas, bz.MapUnitX, bz.MapUnitY);
            zones.Add(new ResolvedBossZone(
                bz.Name,
                pos,
                bz.ElevationMeters,
                bz.RadiusMeters ?? _options.DefaultBossAvoidRadiusMeters,
                bz.ClearanceAboveMeters ?? _options.DefaultBossAvoidClearanceAboveMeters,
                bz.ClearanceBelowMeters ?? _options.DefaultBossAvoidClearanceBelowMeters));
        }
        return zones;
    }

    private List<ResolvedChestNode> ResolveActiveNodes(
        ChestMapPlanConfig config,
        AtlasInfo atlas,
        NavMeshPack? navMesh,
        HashSet<string> completed,
        List<ResolvedBossZone> bossZones)
    {
        var overrides = BuildOverrideMap(config);
        var mustEnd = new HashSet<string>(config.MustEndSegmentChestIds ?? [], StringComparer.Ordinal);
        var excluded = new HashSet<string>(config.ExcludedChestIds ?? [], StringComparer.Ordinal);
        foreach (var cave in config.CaveChains ?? [])
            excluded.UnionWith(cave.Steps.Select(s => s.ChestId));
        foreach (var walk in config.WalkChains ?? [])
            excluded.Add(walk.ChestId);
        List<ResolvedChestNode> nodes = [];
        foreach (var entry in config.Chests)
        {
            if (completed.Contains(entry.Id) || excluded.Contains(entry.Id)) continue;
            nodes.Add(ResolveNode(entry, atlas, navMesh, overrides, mustEnd, bossZones));
        }
        return nodes;
    }

    private ResolvedChestNode ResolveNode(
        ChestCatalogEntry entry,
        AtlasInfo atlas,
        NavMeshPack? navMesh,
        Dictionary<string, ChestWaypointOverride> overrides,
        HashSet<string> mustEnd,
        List<ResolvedBossZone> bossZones)
    {
        var world2d = ChestCoordinateTransform.MapUnitsToWorld(atlas, entry.MapUnitX, entry.MapUnitY);
        var chest3d = new ChestPoint3D(world2d.X, world2d.Y, entry.HeightY);
        overrides.TryGetValue(entry.Id, out var ov);

        WorldPoint? vpOverride = null;
        if (ov?.ViewpointOverrideMapXY is { Length: >= 2 } rawVp)
            vpOverride = ChestCoordinateTransform.MapUnitsToWorld(atlas, rawVp[0], rawVp[1]);

        WorldPoint[] transits = [];
        if (ov?.BeforeTransitMapXY is { Length: > 0 } rawTransits)
        {
            transits = rawTransits
                .Where(p => p is { Length: >= 2 })
                .Select(p => ChestCoordinateTransform.MapUnitsToWorld(atlas, p[0], p[1]))
                .ToArray();
        }

        ChestBakedStaticNav.Chest? baked = null;
        Baked(atlas, navMesh)?.TryGetChest(entry.Id, out baked);
        double vpAltOffset = ov?.ViewpointAltitudeAboveChestMeters ??
            baked?.ViewpointAltitudeAboveChestMeters ?? _options.DefaultViewpointAltitudeAboveChestMeters;
        bool underCanopy = ov?.UnderCanopy == true || baked?.UnderCanopy == true ||
            ChestTerrainSampler.HasOverheadCanopy(atlas, navMesh, world2d, entry.HeightY, vpAltOffset, _options.ViewpointLeadMeters, bossZones);
        var exitPolicy = ov?.ExitPolicy ?? baked?.ExitPolicy ??
            (mustEnd.Contains(entry.Id) || underCanopy ? ChestExitPolicy.SegmentEndTeleport : ChestExitPolicy.InPlaceTakeoff);

        var avoidTps = ov?.AvoidTeleports is { Length: > 0 }
            ? new HashSet<string>(ov.AvoidTeleports, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        return new ResolvedChestNode(
            entry,
            chest3d,
            vpOverride,
            vpAltOffset,
            ov?.ForceApproach ?? false,
            exitPolicy,
            transits,
            ov?.IsReviewFlagged ?? false,
            ov?.ReviewReason ?? "",
            underCanopy,
            avoidTps,
            ov?.AfterChestId,
            ov?.PreferredTeleport,
            ov?.SoloSegment ?? false,
            ov?.LevelDepartureMapXY,
            ov?.DescendAtLastTransit ?? false,
            ov?.ExitClearMapXY is [var ex, var ey] ? ChestCoordinateTransform.MapUnitsToWorld(atlas, ex, ey) : null,
            ov?.TransitLiftMeters ?? 0,
            ov?.CapCruiseToViewpoint ?? false);
    }

    private Dictionary<string, (ResolvedTeleport Teleport, double TimeSeconds)> ComputeBestTeleportCosts(
        List<ResolvedChestNode> nodes,
        List<ResolvedTeleport> teleports,
        AtlasInfo atlas,
        NavMeshPack? navMesh,
        List<ResolvedBossZone> bossZones)
    {
        var best = new Dictionary<string, (ResolvedTeleport, double)>(StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            ResolvedTeleport bestTp = teleports[0];
            double bestSec = double.PositiveInfinity;
            var anchor = NodeAnchor(node);
            foreach (var tp in FilterTeleportsForNode(node, teleports))
            {
                var leg = EstimateLeg3DCost(atlas, navMesh, tp.Position, tp.GroundAltitudeMeters, anchor, node.ViewpointAltitude, bossZones);
                if (leg.TimeSeconds < bestSec)
                {
                    bestSec = leg.TimeSeconds;
                    bestTp = tp;
                }
            }
            best[node.Entry.Id] = (bestTp, bestSec);
        }
        return best;
    }

    /// <summary>
    /// Builds globally cost-efficient segments using real 3D obstacle travel time vs teleport overhead,
    /// deferring SegmentEndTeleport chests to segment tails so they never prematurely fragment regular chains.
    /// </summary>
    private List<SegmentBucket> BuildCostDrivenSegments(
        List<ResolvedChestNode> nodes,
        List<ResolvedTeleport> teleports,
        Dictionary<string, (ResolvedTeleport Teleport, double TimeSeconds)> bestTpMap,
        AtlasInfo atlas,
        NavMeshPack? navMesh,
        List<ResolvedBossZone> bossZones)
    {
        var unvisited = new List<ResolvedChestNode>(nodes);
        var soloBuckets = ExtractSoloSegments(unvisited, bestTpMap);
        List<SegmentBucket> buckets = [];

        while (unvisited.Count > 0)
        {
            // Group remaining chests by their optimal 3D teleport and seed from the largest remaining cluster.
            var byTp = unvisited
                .GroupBy(n => bestTpMap[n.Entry.Id].Teleport)
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key.Name, StringComparer.Ordinal)
                .First();

            var seedTp = byTp.Key;
            var clusterList = byTp.ToList();
            var regularSeeds = clusterList.Where(c => !c.IsTerminal).ToList();
            var seedPool = regularSeeds.Count > 0 ? regularSeeds : clusterList;

            var first = seedPool
                .OrderBy(c => EstimateLeg3DCost(atlas, navMesh, seedTp.Position, seedTp.GroundAltitudeMeters, NodeAnchor(c), c.ViewpointAltitude, bossZones).TimeSeconds)
                .First();

            var bucket = new SegmentBucket(seedTp);
            bucket.Chests.Add(first);
            unvisited.Remove(first);

            var firstLeg = EstimateLeg3DCost(atlas, navMesh, seedTp.Position, seedTp.GroundAltitudeMeters, NodeAnchor(first), first.ViewpointAltitude, bossZones);
            double usedDist = firstLeg.HorizontalMeters;
            var curPos = NodeAnchor(first);
            double curAlt = first.ViewpointAltitude;

            // Chain all regular chests where direct 3D flight beats teleport + best-TP 3D flight,
            // reserving the final slot for at most one nearby SegmentEndTeleport chest when finishing.
            while (!bucket.Chests[^1].IsTerminal && unvisited.Count > 0 && bucket.Chests.Count < _options.MaxChestsPerSegment)
            {
                bool onlyLastSlotLeft = bucket.Chests.Count == _options.MaxChestsPerSegment - 1;
                if (!onlyLastSlotLeft && TryPickNext(unvisited, terminalOnly: false, seedTp.Name, curPos, curAlt, usedDist, bestTpMap, atlas, navMesh, bossZones, out var nextReg, out double regDist))
                {
                    bucket.Chests.Add(nextReg);
                    unvisited.Remove(nextReg);
                    usedDist += regDist;
                    curPos = NodeAnchor(nextReg);
                    curAlt = nextReg.ViewpointAltitude;
                    continue;
                }
                if (TryPickNext(unvisited, terminalOnly: true, seedTp.Name, curPos, curAlt, usedDist, bestTpMap, atlas, navMesh, bossZones, out var bestTerm, out double termDist))
                {
                    bucket.Chests.Add(bestTerm);
                    unvisited.Remove(bestTerm);
                    usedDist += termDist;
                }
                else if (onlyLastSlotLeft && TryPickNext(unvisited, terminalOnly: false, seedTp.Name, curPos, curAlt, usedDist, bestTpMap, atlas, navMesh, bossZones, out var lastReg, out _))
                {
                    bucket.Chests.Add(lastReg);
                    unvisited.Remove(lastReg);
                }
                break;
            }

            buckets.Add(bucket);
        }

        buckets.AddRange(soloBuckets);
        return buckets;
    }

    private List<ResolvedChestNode> GrowSegmentFromTeleport(
        ResolvedTeleport teleport,
        List<ResolvedChestNode> candidates,
        Dictionary<string, (ResolvedTeleport Teleport, double TimeSeconds)> bestTpMap,
        AtlasInfo atlas,
        NavMeshPack? navMesh,
        List<ResolvedBossZone> bossZones)
    {
        var allowedPool = candidates.Where(c => c.AllowsTeleport(teleport.Name)).ToList();
        var pool = new List<ResolvedChestNode>(allowedPool.Count > 0 ? allowedPool : candidates);
        var regulars = pool.Where(c => !c.IsTerminal).ToList();
        var firstPool = regulars.Count > 0 ? regulars : pool;
        var first = firstPool
            .OrderBy(c => EstimateLeg3DCost(atlas, navMesh, teleport.Position, teleport.GroundAltitudeMeters, NodeAnchor(c), c.ViewpointAltitude, bossZones).TimeSeconds)
            .First();

        List<ResolvedChestNode> picked = [first];
        pool.Remove(first);
        double usedDist = teleport.Position.DistanceTo(NodeAnchor(first));
        var curPos = NodeAnchor(first);
        double curAlt = first.ViewpointAltitude;

        while (!picked[^1].IsTerminal && pool.Count > 0 && picked.Count < _options.MaxChestsPerSegment)
        {
            bool lastSlot = picked.Count == _options.MaxChestsPerSegment - 1;
            if (!lastSlot && TryPickNext(pool, terminalOnly: false, teleport.Name, curPos, curAlt, usedDist, bestTpMap, atlas, navMesh, bossZones, out var nextReg, out double nextDist))
            {
                picked.Add(nextReg);
                pool.Remove(nextReg);
                usedDist += nextDist;
                curPos = NodeAnchor(nextReg);
                curAlt = nextReg.ViewpointAltitude;
                continue;
            }
            if (TryPickNext(pool, terminalOnly: true, teleport.Name, curPos, curAlt, usedDist, bestTpMap, atlas, navMesh, bossZones, out var bestTerm, out _))
            {
                picked.Add(bestTerm);
                pool.Remove(bestTerm);
            }
            break;
        }
        return picked;
    }

    private bool TryPickNext(
        List<ResolvedChestNode> pool,
        bool terminalOnly,
        string segmentTeleportName,
        WorldPoint curPos,
        double curAlt,
        double usedDist,
        Dictionary<string, (ResolvedTeleport Teleport, double TimeSeconds)> bestTpMap,
        AtlasInfo atlas,
        NavMeshPack? navMesh,
        List<ResolvedBossZone> bossZones,
        out ResolvedChestNode bestNode,
        out double bestDist)
    {
        bestNode = null!;
        bestDist = 0;
        double bestTime = double.PositiveInfinity;
        foreach (var cand in pool)
        {
            if (cand.IsTerminal != terminalOnly || !cand.AllowsTeleport(segmentTeleportName)) continue;
            var leg = EstimateLeg3DCost(atlas, navMesh, curPos, curAlt, NodeAnchor(cand), cand.ViewpointAltitude, bossZones);
            double tpAlt = _options.TeleportOverheadSeconds + bestTpMap[cand.Entry.Id].TimeSeconds;
            if (leg.TimeSeconds <= tpAlt && leg.HorizontalMeters <= _options.MaxDirectLegMeters &&
                usedDist + leg.HorizontalMeters <= _options.MaxSegmentFlightMeters && leg.TimeSeconds < bestTime)
            {
                bestTime = leg.TimeSeconds;
                bestNode = cand;
                bestDist = leg.HorizontalMeters;
            }
        }
        return bestNode != null;
    }

    private LegCost EstimateLeg3DCost(
        AtlasInfo atlas,
        NavMeshPack? navMesh,
        WorldPoint fromPos,
        double fromAlt,
        WorldPoint toPos,
        double toTargetAlt,
        List<ResolvedBossZone> bossZones)
    {
        double hDist = fromPos.DistanceTo(toPos);
        double maxCeiling = ChestTerrainSampler.SamplePathMaxObstacleAltitude(
            atlas, navMesh, fromPos, toPos, _options.SampleStepMeters, Math.Max(fromAlt, toTargetAlt),
            bossZones, fromAlt, toTargetAlt, Baked(atlas, navMesh), TerrainSampled, MissingTerrain);
        double cruiseAlt = Math.Max(Math.Max(fromAlt, toTargetAlt), maxCeiling + _options.SafeObstacleClearanceMeters);
        double climb = Math.Max(0.0, cruiseAlt - fromAlt);
        double descend = Math.Max(0.0, cruiseAlt - toTargetAlt);
        double timeSec =
            hDist / _options.HorizontalCruiseMetersPerSecond +
            ChestFlightMath.SecondsForDelta(climb, _options) * _options.ClimbTimePenaltyMultiplier +
            Math.Abs(ChestFlightMath.SecondsForDelta(-descend, _options)) * _options.DescendTimePenaltyMultiplier;
        return new LegCost(timeSec, hDist, climb, descend);
    }

    private List<ResolvedChestNode> OrderNearestBy3DCost(
        ResolvedTeleport start,
        List<ResolvedChestNode> items,
        AtlasInfo atlas,
        NavMeshPack? navMesh,
        List<ResolvedBossZone> bossZones)
    {
        var pool = new List<ResolvedChestNode>(items);
        List<ResolvedChestNode> ordered = [];
        var curPos = start.Position;
        double curAlt = start.GroundAltitudeMeters + _options.TakeoffInitialLiftMeters;
        while (pool.Count > 0)
        {
            int best = 0;
            double bestCost = double.PositiveInfinity;
            for (int i = 0; i < pool.Count; i++)
            {
                double cost = EstimateLeg3DCost(atlas, navMesh, curPos, curAlt, NodeAnchor(pool[i]), pool[i].ViewpointAltitude, bossZones).TimeSeconds;
                if (cost < bestCost)
                {
                    bestCost = cost;
                    best = i;
                }
            }
            ordered.Add(pool[best]);
            curPos = NodeAnchor(pool[best]);
            curAlt = pool[best].ViewpointAltitude;
            pool.RemoveAt(best);
        }
        return ordered;
    }

    /// <summary>
    /// Orders segment chests via 3D travel-time nearest-neighbor + 2-opt while locking any SegmentEndTeleport chest to the tail.
    /// </summary>
    private List<ResolvedChestNode> OrderBucketWithTerminalConstraint(
        ResolvedTeleport start,
        List<ResolvedChestNode> chests,
        AtlasInfo atlas,
        NavMeshPack? navMesh,
        List<ResolvedBossZone> bossZones)
    {
        var (free, deferred) = SeparateDeferredFollowers(chests);
        var terminals = free.Where(c => c.IsTerminal).ToList();
        var regulars = free.Where(c => !c.IsTerminal).ToList();
        var orderedRegulars = OrderNearestBy3DCost(start, regulars, atlas, navMesh, bossZones);

        double TotalChainTime(List<ResolvedChestNode> seq)
        {
            double total = 0;
            var pos = start.Position;
            double alt = start.GroundAltitudeMeters + _options.TakeoffInitialLiftMeters;
            foreach (var n in seq)
            {
                total += EstimateLeg3DCost(atlas, navMesh, pos, alt, NodeAnchor(n), n.ViewpointAltitude, bossZones).TimeSeconds;
                pos = NodeAnchor(n);
                alt = n.ViewpointAltitude;
            }
            if (terminals.Count > 0)
                total += EstimateLeg3DCost(atlas, navMesh, pos, alt, NodeAnchor(terminals[0]), terminals[0].ViewpointAltitude, bossZones).TimeSeconds;
            return total;
        }

        if (orderedRegulars.Count >= 3)
        {
            double currentCost = TotalChainTime(orderedRegulars);
            bool improved = true;
            while (improved)
            {
                improved = false;
                for (int i = 0; i < orderedRegulars.Count - 1; i++)
                {
                    for (int j = i + 1; j < orderedRegulars.Count; j++)
                    {
                        orderedRegulars.Reverse(i, j - i + 1);
                        double candCost = TotalChainTime(orderedRegulars);
                        if (candCost + 0.25 < currentCost)
                        {
                            currentCost = candCost;
                            improved = true;
                        }
                        else
                        {
                            orderedRegulars.Reverse(i, j - i + 1);
                        }
                    }
                }
            }
        }

        orderedRegulars.AddRange(terminals);
        return InsertDeferredFollowers(orderedRegulars, deferred);
    }

    /// <summary>
    /// Splits any post-ordering direct leg that crosses a tall mountain or boss cylinder more slowly than teleporting.
    /// </summary>
    private List<SegmentBucket> SplitExpensiveLegs(
        ResolvedTeleport initialTeleport,
        List<ResolvedChestNode> ordered,
        Dictionary<string, (ResolvedTeleport Teleport, double TimeSeconds)> bestTpMap,
        AtlasInfo atlas,
        NavMeshPack? navMesh,
        List<ResolvedBossZone> bossZones)
    {
        List<SegmentBucket> result = [];
        if (ordered.Count == 0) return result;

        var current = new SegmentBucket(initialTeleport);
        current.Chests.Add(ordered[0]);
        for (int i = 1; i < ordered.Count; i++)
        {
            var prev = ordered[i - 1];
            var next = ordered[i];
            var direct = EstimateLeg3DCost(atlas, navMesh, NodeAnchor(prev), prev.ViewpointAltitude, NodeAnchor(next), next.ViewpointAltitude, bossZones);
            double tpAlt = _options.TeleportOverheadSeconds + bestTpMap[next.Entry.Id].TimeSeconds;
            if ((!IsOrderBoundPair(prev, next) && direct.TimeSeconds > tpAlt) || direct.HorizontalMeters > _options.MaxDirectLegMeters)
            {
                result.Add(current);
                current = new SegmentBucket(bestTpMap[next.Entry.Id].Teleport);
            }
            current.Chests.Add(next);
        }
        result.Add(current);
        return result;
    }

    private PlannedChestSegment BuildSegmentFromOrderedChests(
        string segmentId,
        string mapId,
        AtlasInfo atlas,
        NavMeshPack? navMesh,
        ResolvedTeleport teleport,
        List<ResolvedChestNode> orderedChests,
        List<ResolvedBossZone> bossZones)
    {
        List<Waypoint> waypoints = [];
        var checkpoints = new Dictionary<int, ChestCheckpointSpec>();

        waypoints.Add(new Waypoint(
            teleport.Position.X,
            teleport.Position.Y,
            Kind: WaypointKind.Takeoff,
            Radius: _options.TakeoffWaypointRadiusMeters,
            Travel: Travel.Ground,
            Teleport: teleport.TeleportPin,
            AltitudeSeconds: 0,
            AltitudeMode: AltitudeMode.Stop,
            BossName: teleport.BossName,
            BossLocale: teleport.BossLocale));

        var currentPos = teleport.Position;
        // A surveyed low exit belongs to this solo route, not other routes sharing the pin.
        bool levelExit = orderedChests is [{ SoloSegment: true, LevelDepartureMapXY: not null } first] &&
            string.Equals(first.PreferredTeleport, teleport.Name, StringComparison.OrdinalIgnoreCase);
        if (levelExit)
            teleport = teleport with
            {
                DepartureClearPoints = orderedChests[0].LevelDepartureMapXY!
                    .Select(p => ChestCoordinateTransform.MapUnitsToWorld(atlas, p[0], p[1])).ToArray(),
                DepartureLiftMeters = 1.0
            };
        bool hasClear = teleport.DepartureClearPoints is { Length: > 0 };
        double? clearLaunchLift = hasClear ? Math.Clamp(teleport.DepartureLiftMeters ?? 1.0, 1.0, 6.0) : null;
        double currentAlt = teleport.GroundAltitudeMeters + (clearLaunchLift ?? _options.TakeoffInitialLiftMeters);
        int departureWaypointIdx = 0;
        if (hasClear)
        {
            for (int d = 0; d < teleport.DepartureClearPoints!.Length; d++)
            {
                var pt = teleport.DepartureClearPoints[d];
                bool isLast = d == teleport.DepartureClearPoints.Length - 1;
                waypoints.Add(new Waypoint(pt.X, pt.Y, Kind: isLast ? WaypointKind.Stop : WaypointKind.Pass,
                    Radius: isLast ? _options.ViewpointWaypointRadiusMeters : _options.TransitWaypointRadiusMeters,
                    Travel: Travel.Air, AltitudeSeconds: 0, AltitudeMode: AltitudeMode.Stop));
                currentPos = pt;
                departureWaypointIdx = waypoints.Count - 1;
            }
        }

        for (int cIdx = 0; cIdx < orderedChests.Count; cIdx++)
        {
            var chest = orderedChests[cIdx];
            // Leave the previous chest at its restored height. Attach the next climb to the clear stop.
            if (cIdx > 0 && orderedChests[cIdx - 1].ExitClearPoint is { } clear)
            {
                currentPos = clear;
                departureWaypointIdx = waypoints.Count;
                waypoints.Add(new(clear.X, clear.Y, Kind: WaypointKind.Stop, Radius: _options.ViewpointWaypointRadiusMeters,
                    Travel: Travel.Air, AltitudeSeconds: 0, AltitudeMode: AltitudeMode.Stop));
            }
            var chest2d = chest.ChestPosition.ToWorld2D();
            var approachOrigin = chest.BeforeTransitPoints.Length > 0 ? chest.BeforeTransitPoints[^1] : currentPos;
            // Keep NodeAnchor unchanged for costing. Only the final approach uses the baked lead.
            var viewpoint = chest.ViewpointOverride
                ?? Baked(atlas, navMesh)?.Viewpoint(atlas, chest.Entry.Id, teleport.Position, checkpoints.Values)
                ?? ChestTerrainSampler.ComputeLeadViewpoint(approachOrigin, chest2d, chest.ChestPosition.Z,
                    chest.ViewpointAltitudeAboveChestMeters, _options.ViewpointLeadMeters, atlas, navMesh, bossZones);
            CanopyResolved?.Invoke(chest.Entry.Id, chest.UnderCanopy);
            double targetViewpointAlt = chest.ChestPosition.Z + chest.ViewpointAltitudeAboveChestMeters;

            List<WorldPoint> legTargets = [.. chest.BeforeTransitPoints, viewpoint];
            bool underCanopyEntry = chest.UnderCanopy && chest.BeforeTransitPoints.Length > 0;
            // Only the approach to the first relay samples the overhead terrain.
            int dropIndex = chest.DescendAtLastTransit ? chest.BeforeTransitPoints.Length - 1 : 0;
            for (int t = 0; t < legTargets.Count; t++)
            {
                bool isFinalViewpoint = t == legTargets.Count - 1;
                bool isCanopyEntryDrop = underCanopyEntry && t == dropIndex;
                bool insideCanopy = underCanopyEntry && t > 0;
                var legGoal = legTargets[t];

                if (!levelExit && !insideCanopy)
                {
                    double safeCruiseAlt;
                    if (chest.CapCruiseToViewpoint)
                    {
                        safeCruiseAlt = Math.Max(currentAlt, chest.ViewpointAltitude + _options.SafeObstacleClearanceMeters);
                    }
                    else
                    {
                        double maxCeiling = ChestTerrainSampler.SamplePathMaxObstacleAltitude(
                            atlas, navMesh, currentPos, legGoal, _options.SampleStepMeters,
                            fallbackAltitude: Math.Max(currentAlt, chest.ViewpointAltitude),
                            bossZones: bossZones,
                            fromAlt: currentAlt,
                            toAlt: chest.ViewpointAltitude, baked: Baked(atlas, navMesh),
                            terrainSampled: TerrainSampled, missingTerrain: MissingTerrain);
                        safeCruiseAlt = Math.Max(Math.Max(currentAlt, chest.ViewpointAltitude), maxCeiling + _options.SafeObstacleClearanceMeters);
                    }

                    double climbDelta = safeCruiseAlt - currentAlt;
                    double climbSec = ComputeAltitudeSeconds(climbDelta);
                    if (climbSec > 0)
                    {
                        var dep = waypoints[departureWaypointIdx];
                        bool canMergeIntoDeparture = !checkpoints.ContainsKey(departureWaypointIdx) && dep.AltitudeSeconds >= 0;
                        if (canMergeIntoDeparture)
                        {
                            double combined = ChestFlightMath.MetersForHold(dep.AltitudeSeconds, _options) +
                                ChestFlightMath.MetersForHold(climbSec, _options);
                            double mergedSec = Math.Min(ChestFlightMath.SecondsForDelta(combined, _options), _options.MaxAltitudeCommandSeconds);
                            waypoints[departureWaypointIdx] = dep with { AltitudeSeconds = Math.Round(mergedSec, 2), AltitudeMode = AltitudeMode.Stop };
                        }
                        else
                        {
                            // Never mix post-chest departure climb into a chest viewpoint's arrival descent.
                            // Use a wide radius so the aircraft climbs in place without flying back into terrain/ores.
                            waypoints.Add(new Waypoint(
                                currentPos.X,
                                currentPos.Y,
                                Kind: WaypointKind.Stop,
                                Radius: Math.Max(_options.TransitWaypointRadiusMeters, 20.0),
                                Travel: Travel.Air,
                                AltitudeSeconds: climbSec,
                                AltitudeMode: AltitudeMode.Stop));
                            departureWaypointIdx = waypoints.Count - 1;
                        }
                        currentAlt = safeCruiseAlt;
                    }
                }

                double descendSec = 0;
                bool adjustAtView = isFinalViewpoint && (!underCanopyEntry || chest.TransitLiftMeters > 0);
                if (!levelExit && (isCanopyEntryDrop || adjustAtView))
                {
                    double goalAlt = targetViewpointAlt + (isCanopyEntryDrop ? chest.TransitLiftMeters : 0);
                    double delta = goalAlt - currentAlt;
                    descendSec = chest.TransitLiftMeters > 0 ? ComputeCaveAltitudeSeconds(delta) : ComputeAltitudeSeconds(delta);
                    if (descendSec < 0 || (descendSec > 0 && chest.TransitLiftMeters > 0))
                        currentAlt = Math.Max(goalAlt, chest.ChestPosition.Z);
                }

                waypoints.Add(new Waypoint(
                    legGoal.X,
                    legGoal.Y,
                    Kind: isFinalViewpoint || isCanopyEntryDrop ? WaypointKind.Stop : WaypointKind.Pass,
                    Radius: isFinalViewpoint ? _options.ViewpointWaypointRadiusMeters : _options.TransitWaypointRadiusMeters,
                    Travel: Travel.Air,
                    AltitudeSeconds: descendSec,
                    AltitudeMode: AltitudeMode.Stop));

                departureWaypointIdx = waypoints.Count - 1;
                currentPos = legGoal;

                if (isFinalViewpoint)
                {
                    checkpoints[departureWaypointIdx] = new ChestCheckpointSpec(
                        WaypointIndex: departureWaypointIdx,
                        WaypointId: $"{segmentId}-vp-{chest.Entry.SourceId}",
                        ChestId: chest.Entry.Id,
                        SourceId: chest.Entry.SourceId,
                        MapId: mapId,
                        ChestPosition: chest.ChestPosition,
                        ViewpointPosition: viewpoint,
                        ViewpointAltitudeAboveChestMeters: chest.ViewpointAltitudeAboveChestMeters,
                        ApproachRadiusMeters: _options.ApproachRadiusMeters,
                        MaxStaySeconds: _options.MaxStaySeconds,
                        ForceApproach: chest.ForceApproach,
                        ExitPolicy: chest.ExitPolicy,
                        IsReviewFlagged: chest.IsReviewFlagged,
                        ReviewReason: chest.ReviewReason);
                }
            }
        }

        var route = new Route(segmentId, segmentId, atlas.Id, atlas.Version, 1,
            [.. waypoints], Flight: true).Checked(atlas);

        return new PlannedChestSegment(segmentId, route, checkpoints, DepartureLaunchLiftMeters: clearLaunchLift);
    }
}
