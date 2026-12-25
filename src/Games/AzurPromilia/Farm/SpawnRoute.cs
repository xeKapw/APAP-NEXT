using Apap.Core;

namespace Apap.Games.AzurPromilia;

public static class SpawnRoute
{
    public static Route Generate(AtlasInfo atlas, NavMeshPack? terrain, KiboMap catalog, KiboSite[] teleports,
        string[] ids, bool nearest, WorldPoint[][] fences, WorldPoint[][] roads, CancellationToken token,
        string travel = "auto", bool patrol = true, string? startId = null, TerrainGrid? surface = null,
        bool merge = true)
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
                Station: new(30, 0, Mode: boss ? "boss" : "normal",
                    Search: "sweep", Combat: "normal", ClosedSweep: true)));
        }
        var first = stops[0];
        var starts = Departures(atlas, teleports, first.Position, startId);
        if (starts.Length == 0) throw new DataError("editor.noSpawnStart");
        var route = new Route("", first.Interaction, atlas.Id, atlas.Version, 0, [starts[0], .. stops],
            fences, roads, Purpose: RoutePurpose.Mixed, FarmVersion: 1).Checked(atlas);
        var planner = new GroundPlanner(atlas, route, terrain);
        if (planner.Layers is not { } layers || terrain?.Layers is not { } grid) throw new DataError("route.flightTerrain");
        SpawnFlight? flight = travel == "ground" ? null : new(atlas, terrain, grid, layers, route, travel == "air", surface);
        route = Connect(route, starts, layers, atlas.UnitsPerMeter, token, nearest, flight, bosses, merge);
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

    // Rank actual landing/target pairs, including the very first visit. With a
    // manual order, only try alternative departures for the first selected site.
    private static IEnumerable<(Waypoint Start, int Index)> Candidates(
        List<Waypoint> pending, Waypoint[] starts, bool nearest)
    {
        if (!nearest) return starts.Take(5).Select(s => (s, 0));
        IEnumerable<(Waypoint Start, int Index)> From(Waypoint start) =>
            Enumerable.Range(0, pending.Count).OrderBy(i => start.Position.DistanceTo(pending[i].Position))
                .Take(3).Select(i => (start, i));
        if (starts.Length == 1) return From(starts[0]);
        return starts.OrderBy(s => pending.Min(p => s.Position.DistanceTo(p.Position))).Take(5)
            .SelectMany(From).OrderBy(pair => pair.Start.Position.DistanceTo(pending[pair.Index].Position));
    }

    private static Waypoint MergeNearby(Waypoint center, List<Waypoint> pending, GroundLayers layers,
        bool nearest, CancellationToken token)
    {
        if (center.Station?.Mode != "normal") return center;
        List<Waypoint> group = [center];
        for (int i = 0; i < pending.Count;)
        {
            token.ThrowIfCancellationRequested();
            var p = pending[i];
            if (p.Station?.Mode != "normal" || !group.All(q => layers.ShareSpawn(q.Position, p.Position)))
            {
                if (!nearest) break;
                i++;
                continue;
            }
            group.Add(p);
            pending.RemoveAt(i);
        }
        if (group.Count == 1) return center;
        var names = group.SelectMany(p => p.Interaction.Split('、', StringSplitOptions.RemoveEmptyEntries)).Distinct();
        return center with { Interaction = string.Join("、", names) };
    }

    internal static Route Connect(Route route, Waypoint[] starts, GroundLayers layers, double units,
        CancellationToken token, bool nearest = false, SpawnFlight? flight = null, WorldPoint[]? bosses = null,
        bool merge = false)
    {
        var pending = route.Points.Skip(1).ToList();
        List<Waypoint> result = [starts[0]];
        double? floor = null;
        while (pending.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var order = Candidates(pending, result.Count == 1 ? starts : [result[^1]], nearest).ToArray();
            int chosen = order[0].Index;
            Waypoint[]? link = null;
            foreach (var (start, j) in order)
            {
                var stop = pending[j];
                bool CorrectBoss(WorldPoint p) => stop.Station?.Mode != "boss" ||
                    stop.Station.ResolveBoss(p, bosses ?? []) == stop.Position;
                var from = floor ?? start.Height;
                bool TryAir()
                {
                    var air = flight?.TryPlan(start, stop, from, token);
                    if (air != null && CorrectBoss(air[^1].Position) && result.Count + air.Length + pending.Count - 2 <= 4096)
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
            var selected = pending[chosen];
            pending.RemoveAt(chosen);
            if (link == null)
            {
                // Leave a visible gap. Never omit an unreachable selection.
                if (result.Count == 1) result[0] = order[0].Start;
                result.Add(selected);
                floor = null;
                continue;
            }
            // A bank or landing substituted for an inaccessible habitat may
            // already be at the edge of its search range. Keep it independent.
            if (merge && link[^1].Position == selected.Position)
                link[^1] = MergeNearby(link[^1], pending, layers, nearest, token);
            result[^1] = link[0];
            result.AddRange(link[1..]);
        }
        return route with { Points = [.. result] };
    }
}
