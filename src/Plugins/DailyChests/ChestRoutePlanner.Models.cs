using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Plugins.DailyChests;

public sealed partial class ChestRoutePlanner
{
    private sealed record ResolvedTeleport(
        string Name,
        WorldPoint TeleportPin,
        WorldPoint Position,
        double GroundAltitudeMeters,
        string? BossName = null,
        string? BossLocale = null,
        WorldPoint[]? DepartureClearPoints = null,
        double? DepartureLiftMeters = null);

    private sealed record ResolvedChestNode(
        ChestCatalogEntry Entry,
        ChestPoint3D ChestPosition,
        WorldPoint? ViewpointOverride,
        double ViewpointAltitudeAboveChestMeters,
        bool ForceApproach,
        ChestExitPolicy ExitPolicy,
        WorldPoint[] BeforeTransitPoints,
        bool IsReviewFlagged,
        string ReviewReason,
        bool UnderCanopy,
        HashSet<string> AvoidTeleports,
        string? AfterChestId,
        string? PreferredTeleport,
        bool SoloSegment,
        double[][]? LevelDepartureMapXY,
        bool DescendAtLastTransit,
        WorldPoint? ExitClearPoint,
        double TransitLiftMeters,
        bool CapCruiseToViewpoint = false)
    {
        public double ViewpointAltitude => ChestPosition.Z + Math.Max(0.0, ViewpointAltitudeAboveChestMeters);
        public bool IsTerminal => ExitPolicy == ChestExitPolicy.SegmentEndTeleport;
        public bool AllowsTeleport(string teleportName) => AvoidTeleports.Count == 0 || !AvoidTeleports.Contains(teleportName);
    }

    private sealed class SegmentBucket(ResolvedTeleport teleport)
    {
        public ResolvedTeleport Teleport { get; } = teleport;
        public List<ResolvedChestNode> Chests { get; } = [];
    }

    private readonly record struct LegCost(double TimeSeconds, double HorizontalMeters, double ClimbMeters, double DescendMeters);
}
