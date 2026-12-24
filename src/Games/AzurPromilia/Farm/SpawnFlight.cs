using Apap.Core;

namespace Apap.Games.AzurPromilia;

// Compile each flight independently. The next visit is on the ground, so no vertical
// estimate, action or layer from the preceding flight can carry across the fight.
internal sealed class SpawnFlight(AtlasInfo atlas, NavMeshPack mesh, LayerGrid grid, GroundLayers ground,
    Route route, bool preferAir, TerrainGrid? surface)
{
    private const double Clearance = 18;
    private int _next;

    internal bool FlyFirst(Waypoint start, Waypoint goal) =>
        preferAir || atlas.DistanceMeters(start.Position, goal.Position) >= 90;

    internal bool Detour(Waypoint start, Waypoint goal, WorldPoint[] walk, double? from, double? to)
    {
        double span = atlas.DistanceMeters(start.Position, goal.Position);
        double distance = Geometry.Length(walk) / atlas.UnitsPerMeter;
        return distance >= 100 || distance > span * 1.55 && distance - span >= 24 ||
            from is double a && to is double b && Math.Abs(a - b) >= 12;
    }

    private bool Allowed(WorldPoint a, WorldPoint b)
    {
        if (route.Boundary is { } boundary && (!Geometry.Inside(a, boundary) || Geometry.Crosses(a, b, boundary)))
            return false;
        foreach (var fence in route.Fences ?? [])
        {
            if (Geometry.Inside(a, fence) || Geometry.Inside(b, fence) || Geometry.Crosses(a, b, fence)) return false;
        }
        return true;
    }

    // A layered ceiling, tree or wall can block vertical motion even at a walkable point.
    private double? Pad(WorldPoint p, double? expected)
    {
        var c = mesh.TerrainAt(atlas, p, grid);
        if (c.Layers is not [{ Kind: >= 3, Links: not 0 } floor] || c.TreeTop.HasValue ||
            c.FlightTop is not double top || top - floor.Height > 2 ||
            expected is double z && Math.Abs(z - floor.Height) > 2) return null;
        return expected ?? floor.Height;
    }

    private Waypoint? FindPad(Waypoint point, double? expected, bool launch, CancellationToken token)
    {
        var origin = point.Position;
        if (!Allowed(origin, origin)) return null;
        if (Pad(origin, expected) is double z) return point with { Height = z };
        var center = mesh.WorldToScene(atlas, origin);
        // Search locally. A nearby pad on a different floor still needs a real walking link.
        bool shore = !launch && !ground.CanStand(origin);
        int range = point.Station?.Mode == "boss" ? 46 : shore ? 18 : 32;
        int attempts = 0;
        for (int r = 4; r <= range; r += 2)
        {
            for (int i = 0; i < 12; i++)
            {
                token.ThrowIfCancellationRequested();
                var p = mesh.SceneToWorld(atlas, Geometry.Offset(center, i * 30, r));
                if (!atlas.Contains(p) || Pad(p, null) is not double h || !Allowed(origin, p)) continue;
                if (shore)
                    return point with { X = p.X, Y = p.Y, Height = h };
                var walk = launch
                    ? ground.Find(origin, p, 0, null, token, false, expected, h)
                    : ground.Find(p, origin, 0, null, token, false, h, expected);
                if (walk.Length > 0 && Geometry.Length(walk) <= (range + 8) * atlas.UnitsPerMeter)
                    return new(p.X, p.Y, Height: h, PointId: Id());
                if (++attempts >= 12) return null;
            }
        }
        return null;
    }

    private string Id() => $"f{++_next}";

    internal Waypoint[]? TryPlan(Waypoint start, Waypoint goal, double? from, CancellationToken token)
    {
        if (atlas.DistanceMeters(start.Position, goal.Position) < 8) return null;
        var a = FindPad(start, from, true, token);
        if (a == null) return null;
        var b = FindPad(goal, goal.Height, false, token);
        if (b == null || atlas.DistanceMeters(a.Position, b.Position) < 8) return null;
        var path = Corridor(a.Position, b.Position, token);
        if (path == null) return null;

        // Use the cruise compiler's moving holds. A cliff or water can lack a walkable
        // floor. Use the relief there with extra clearance, never for a takeoff or landing.
        double? Elevation(WorldPoint p)
        {
            var t = mesh.TerrainAt(atlas, p, grid);
            if (t.Wall || t.Clipped) return null;
            double? baseZ = surface?.Elevation(p) ?? t.Ground;
            if (baseZ is not double z) return null;
            double top = Math.Max(t.Obstacle ?? double.MinValue, t.TreeTop ?? double.MinValue);
            if (t.Ground == null && t.Layers.Length == 0) z += 12;
            return Math.Max(z, top - Clearance + 8);
        }
        var polyline = new Route("", route.Name, atlas.Id, atlas.Version, 0, path, Flight: true);
        var plan = FlightPlanner.GenerateCore(polyline, atlas, Elevation, Clearance, false, a.Height, token,
            new(p => mesh.WorldToScene(atlas, p), p => mesh.TerrainAt(atlas, p, grid)), false);
        if (plan == null || plan.Route.Points[^1].AltitudeSeconds > 0) return null;
        var track = plan.Route.Points;
        List<Waypoint> link = [];
        if (a.PointId != start.PointId) link.Add(start);
        for (int j = 0; j < track.Length; j++)
        {
            var p = track[j];
            if (j > 0 && !Allowed(track[j - 1].Position, p.Position)) return null;
            var wp = j == 0 ? a : j == track.Length - 1 ? b with { Travel = Travel.Air }
                : new Waypoint(p.X, p.Y, WaypointKind.Pass, p.Radius, Travel: Travel.Air, PointId: Id());
            if (p.AltitudeSeconds != 0)
            {
                // Keep the incoming descent before the visit and the next lift after it.
                var action = RouteMovement.Lift(p.AltitudeSeconds, p.AltitudeMode);
                wp = wp with { Actions = [.. wp.Actions ?? [], action] };
            }
            link.Add(wp);
        }
        if (b.Station == null) link.Add(goal);
        return [.. link];
    }

    // The cruise planner only changes height. Route around a blocked chord before
    // asking it for holds, bounding both the detour and the number of searches.
    private Waypoint[]? Corridor(WorldPoint a, WorldPoint b, CancellationToken token)
    {
        bool Clear(WorldPoint p, WorldPoint q)
        {
            token.ThrowIfCancellationRequested();
            if (!atlas.Contains(p) || !atlas.Contains(q) || !Allowed(p, q)) return false;
            int n = Math.Max(1, (int)Math.Ceiling(atlas.DistanceMeters(p, q) * 2));
            for (int i = 0; i <= n; i++)
                if (mesh.AirWall(atlas, Geometry.Lerp(p, q, i / (double)n))) return false;
            return true;
        }
        Waypoint start = new(a.X, a.Y, WaypointKind.Takeoff);
        Waypoint end = new(b.X, b.Y, Travel: Travel.Air);
        if (Clear(a, b)) return [start, end];
        double distance = a.DistanceTo(b), units = atlas.UnitsPerMeter;
        double right = (a.Y - b.Y) / distance, down = (b.X - a.X) / distance;
        foreach (double metres in new[] { 12, 24, 48, 80, 120, 180, 240 })
        {
            if (metres * units > distance * .6) break;
            foreach (double ratio in new[] { .5, .25, .75, .125, .875 })
            {
                var mid = Geometry.Lerp(a, b, ratio);
                foreach (double offset in new[] { metres * units, -metres * units })
                {
                    var via = new WorldPoint(mid.X + right * offset, mid.Y + down * offset);
                    if (a.DistanceTo(via) + via.DistanceTo(b) > distance * 1.45 ||
                        !Clear(a, via) || !Clear(via, b)) continue;
                    return [start, new(via.X, via.Y, WaypointKind.Pass, 2, Travel: Travel.Air), end];
                }
            }
        }
        return null;
    }
}
