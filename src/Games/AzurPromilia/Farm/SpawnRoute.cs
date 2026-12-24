using Apap.Core;

namespace Apap.Games.AzurPromilia;

public static class SpawnRoute
{
    public static Route Generate(AtlasInfo atlas, NavMeshPack? terrain, KiboMap catalog, KiboSite[] teleports,
        string[] ids, bool nearest, WorldPoint[][] fences, WorldPoint[][] roads, CancellationToken token,
        string travel = "auto", bool patrol = true, string? startId = null, TerrainGrid? surface = null,
        WorldPoint[]? boundary = null)
    {
        if (atlas.Id != catalog.MapId || ids is not { Length: > 0 and < 4096 } || travel is not ("auto" or "air" or "ground"))
            throw new DataError("editor.pickInvalid");
        var sites = catalog.Sites.Where(s => s.Kind is "special" or "boss").ToDictionary(s => s.Id);
        var bosses = sites.Values.Where(s => s.Kind == "boss").Select(s => new WorldPoint(s.X, s.Y)).ToArray();
        var stops = new List<Waypoint>();
        foreach (string id in ids.Distinct())
        {
            if (id == null || !sites.TryGetValue(id, out var site)) throw new DataError("editor.pickInvalid");
            bool boss = site.Kind == "boss";
            double? height = null;
            if (boss && site.Altitude is double z && terrain?.Layers is { } gridAtSite && gridAtSite.Matches(atlas))
            {
                var levels = gridAtSite.At(Cell.Nearest(terrain.WorldToScene(atlas, new(site.X, site.Y))));
                if (levels.Length > 1 && levels.Any(l => l.Kind >= 3 && Math.Abs(l.Height - z) <= 2)) height = z;
            }
            stops.Add(new(site.X, site.Y, Interaction: site.Label, Height: height, PointId: $"p{stops.Count + 2}",
                Station: new(30, 0, 0, Mode: boss ? "boss" : "normal",
                    Search: "sweep", Combat: "normal", ClosedSweep: true)));
        }
        var first = stops[0];
        var starts = Departures(atlas, teleports, first.Position, startId);
        if (starts.Length == 0) throw new DataError("editor.noSpawnStart");
        if (boundary != null)
        {
            Route.CheckBoundary(boundary, atlas);
            starts = starts.Where(p => Geometry.Inside(p.Position, boundary) &&
                !Geometry.Crosses(p.Position, p.Position, boundary)).ToArray();
            if (starts.Length == 0) throw new DataError("route.boundaryPoints");
        }
        var route = new Route("", first.Interaction, atlas.Id, atlas.Version, 0, [starts[0], .. stops],
            fences, roads, Purpose: RoutePurpose.Mixed, FarmVersion: 1) { Boundary = boundary }.Checked(atlas);
        var planner = new GroundPlanner(atlas, route, terrain);
        if (planner.Layers is not { } layers || terrain?.Layers is not { } grid) throw new DataError("route.flightTerrain");
        SpawnFlight? flight = travel == "ground" ? null : new(atlas, terrain, grid, layers, route, travel == "air", surface);
        route = Connect(route, starts, layers, atlas.UnitsPerMeter, token, nearest, flight, bosses);
        int remaining = 4096 - route.Points.Length;
        // Keep the search envelope temporary. A generated patrol never turns on a leash.
        for (int i = 1; i < route.Points.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var p = route.Points[i];
            if (p.Station is not { } area) continue;
            WorldPoint[] ring = patrol && area.Mode == "normal" && remaining >= 10
                ? planner.SuggestSpawnCircuit(p, token) : [];
            if (ring.Length > 0) remaining -= ring.Length + 2;
            route.Points[i] = p with { Station = area with { Sweep = ring.Length > 0 ? ring : null, Laps = ring.Length > 0 ? 1 : 0 } };
        }
        return route.Checked(atlas);
    }

    internal static Waypoint[] Departures(AtlasInfo atlas, KiboSite[] teleports, WorldPoint first, string? id) =>
        teleports.Where(t => t is { Kind: "tp" or "boss", Teleportable: true, Landing: not null }
                && (string.IsNullOrEmpty(id) || t.Id == id))
            .Select(t =>
            {
                var node = TeleportNode.Project(t, atlas.MetersPerPixel);
                bool boss = t.Kind == "boss";
                return node.Depart(new(node.Pin.X, node.Pin.Y, Teleport: node.Pin, Interaction: node.Label, PointId: "p1",
                    BossName: boss ? node.Label : null, BossLocale: boss ? "zh-CN" : null));
            })
            .Where(p => atlas.Contains(p.Position) && atlas.Contains(p.Teleport!.Value))
            .OrderBy(p => p.Position.DistanceTo(first)).ToArray();

    internal static Route Connect(Route route, Waypoint[] starts, GroundLayers layers, double units,
        CancellationToken token, bool nearest = false, SpawnFlight? flight = null, WorldPoint[]? bosses = null)
    {
        var points = route.Points;
        List<Waypoint> result = [starts[0]];
        double? floor = null;
        for (int i = 1; i < points.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var previous = result[^1];
            int[] order = nearest && i > 1 ? [.. Enumerable.Range(i, points.Length - i)
                .OrderBy(j => previous.Position.DistanceTo(points[j].Position)).Take(3)] : [i];
            int chosen = order[0];
            Waypoint[]? link = null;
            foreach (int j in order)
            {
                var stop = points[j];
                bool CorrectBoss(WorldPoint p) => stop.Station?.Mode != "boss" ||
                    stop.Station.ResolveBoss(p, bosses ?? []) == stop.Position;
                foreach (var start in i == 1 ? starts.Take(5) : [previous])
                {
                    var from = floor ?? start.Height;
                    bool TryAir()
                    {
                        var air = flight?.TryPlan(start, stop, from, token);
                        if (air != null && CorrectBoss(air[^1].Position) && result.Count + air.Length - 1 + points.Length - i - 1 <= 4096)
                        {
                            link = air;
                            floor = air[^1].Height;
                            return true;
                        }
                        return false;
                    }
                    bool airFirst = flight?.FlyFirst(start, stop) == true;
                    if (!airFirst || !TryAir())
                    {
                        // An offshore boss marker can be well beyond the near bank.
                        double range = stop.Station?.Mode == "boss" && !layers.CanStand(stop.Position) ? 46 : 18;
                        var path = layers.Find(start.Position, stop.Position, stop.Radius, null, token,
                            false, from, stop.Height, spawnRadius: range * units);
                        double? destination = layers.PlannedHeight;
                        bool walk = path.Length > 0 && CorrectBoss(path[^1]);
                        if (!airFirst && flight != null && (!walk || flight.Detour(start, stop, path, from, destination))) TryAir();
                        if (link == null && walk)
                        {
                            var p = path[^1];
                            link = [start, p == stop.Position ? stop : stop with { X = p.X, Y = p.Y, Height = destination }];
                            floor = destination;
                        }
                    }
                    if (link == null) continue;
                    chosen = j;
                    break;
                }
                if (link != null) break;
            }
            (points[i], points[chosen]) = (points[chosen], points[i]);
            if (link == null)
            {
                // Leave a visible gap. Never omit an unreachable selection.
                result.Add(points[i]);
                floor = null;
                continue;
            }
            result[^1] = link[0];
            result.AddRange(link[1..]);
        }
        return route with { Points = [.. result] };
    }
}
