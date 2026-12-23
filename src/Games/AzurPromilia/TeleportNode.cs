using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

// Relief coordinates are image pixels. Project the click and landing separately, preserving Z in metres.
public sealed record TeleportNode(string Id, string Label, WorldPoint Pin, WorldPoint? Landing, double? LandingAltitude)
{
    internal static TeleportNode Project(KiboSite site, double scale) =>
        new(site.Id, site.Label, new(site.X * scale, site.Y * scale),
            site.Landing is { } p ? new(p.X * scale, p.Y * scale) : null, site.LandingAltitude);

    internal static TeleportNode? Find(TeleportNode[] nodes, WorldPoint pin, double tolerance = 1) =>
        Array.Find(nodes, n => n.Pin.DistanceTo(pin) <= tolerance);

    internal Waypoint Depart(Waypoint first) => Landing is { } p
        ? first with { X = p.X, Y = p.Y, Height = first.Kind == WaypointKind.Takeoff ? null : LandingAltitude }
        : first;

    // Old routes duplicated the marker in X/Y. Never relocate authored stops, camps or boss origins.
    internal static Route Resolve(Route route, TeleportNode[] nodes)
    {
        if (route.Points[0] is not { Teleport: { } pin, Station: null, Kind: WaypointKind.Takeoff or WaypointKind.Stop or WaypointKind.Pass } first ||
            !string.IsNullOrWhiteSpace(first.BossName) || first.Position.DistanceTo(pin) > .01 ||
            Find(nodes, pin) is not { Landing: not null } node) return route;
        var points = route.Points.ToArray();
        points[0] = node.Depart(first);
        return route with { Points = points };
    }
}
