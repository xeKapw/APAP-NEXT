using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Plugins.DailyChests;

public sealed partial class ChestRoutePlanner
{
    private readonly IReadOnlyDictionary<string, ChestBakedStaticNav>? _bakedByMap;

    public ChestRoutePlanner(IEnumerable<ChestMapPlanConfig> mapConfigs, ChestPlannerOptions? options,
        IReadOnlyDictionary<string, ChestBakedStaticNav>? bakedByMap) : this(mapConfigs, options)
    {
        _bakedByMap = bakedByMap;
    }

    // Per-instance observers for the offline tool. Never retain global recording state.
    public Action<WorldPoint, WorldPoint, double>? TerrainSampled { get; init; }
    public Action<string, bool>? CanopyResolved { get; init; }
    public Action<WorldPoint, WorldPoint>? MissingTerrain { get; init; }

    internal ChestBakedStaticNav? Baked(AtlasInfo atlas, NavMeshPack? mesh)
    {
        if (mesh != null || _bakedByMap == null) return null;
        string id = ChestCoordinateTransform.NormalizeMapId(atlas.Id);
        return _bakedByMap.TryGetValue(id, out var baked) && baked.MapId == id ? baked : null;
    }

    private List<ResolvedTeleport> ResolveTeleports(
        TeleportAnchorConfig[] configs,
        AtlasInfo atlas,
        NavMeshPack? navMesh)
    {
        List<ResolvedTeleport> result = [];
        foreach (var tp in configs)
        {
            var pin = ChestCoordinateTransform.MapUnitsToWorld(atlas, tp.MapUnitX, tp.MapUnitY);
            var landing = ChestCoordinateTransform.MapUnitsToWorld(
                atlas, tp.EffectiveLandingMapUnitX, tp.EffectiveLandingMapUnitY);
            double alt = Baked(atlas, navMesh)?.TryGetTeleportElevation(tp.Name, out double z) == true
                ? z : tp.ElevationMeters ?? ChestTerrainSampler.SampleTerrainAltitude(atlas, navMesh, landing, fallbackAltitude: 0.0);
            WorldPoint[]? clearPts = tp.DepartureClearMapXY is { Length: > 0 } rawClear
                ? rawClear.Where(p => p is { Length: >= 2 }).Select(p => ChestCoordinateTransform.MapUnitsToWorld(atlas, p[0], p[1])).ToArray()
                : null;
            result.Add(new ResolvedTeleport(tp.Name, pin, landing, alt, tp.BossName, tp.BossLocale, clearPts, tp.DepartureLiftMeters));
        }
        return result;
    }

    private double ComputeAltitudeSeconds(double deltaMeters)
    {
        if (Math.Abs(deltaMeters) < 0.05) return 0;
        double seconds = ChestFlightMath.SecondsForDelta(deltaMeters, _options);
        if (Math.Abs(seconds) < _options.MinAltitudeCommandSeconds) return 0;
        double total = Math.Clamp(seconds, -_options.MaxAltitudeCommandSeconds, _options.MaxAltitudeCommandSeconds);
        return Math.Round(total, 2);
    }

    private static WorldPoint NodeAnchor(ResolvedChestNode node) =>
        node.ViewpointOverride ?? node.ChestPosition.ToWorld2D();
}
