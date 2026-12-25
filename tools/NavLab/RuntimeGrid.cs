using Apap.Core;
using System.Text.Json;
using Route = Apap.Games.AzurPromilia.Route;

namespace Apap.NavLab;

internal static class RuntimeGrid
{
    internal static void Run(string root, string[] args)
    {
        bool export = args[0] == "--export-runtime";
        var folder = Path.Combine(export ? root : args.ElementAtOrDefault(1) ?? root, "content", "games", "azur-promilia", "terrain");
        foreach (string id in new[] { "sprout-valley", "felis" })
        {
            int sid = NavMeshPack.SceneIdFor(id)!.Value;
            if (export)
            {
                var pack = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "APAP-NEXT", "nav_packs");
                var layers = Path.Combine(pack, $"nav_{sid}.aplayers");
                var source = NavMeshPack.LoadFromFiles(id, Path.Combine(pack, $"nav_{sid}.apnav"),
                    Path.Combine(pack, $"nav_graph_{sid}.apgr"), layers);
                Directory.CreateDirectory(folder);
                var file = args.Length == 3 ? Path.GetFullPath(args[sid-99],root) : throw new ArgumentException("--export-runtime <100.npz> <101.npz>");
                if (!Path.GetFileNameWithoutExtension(file).EndsWith(sid.ToString())) throw new InvalidDataException(file);
                source.WriteGrid(Path.Combine(folder, $"nav_{sid}.apgrid"), FlightBake.Raster(source,file));
                File.Copy(layers, Path.Combine(folder, Path.GetFileName(layers)), true);
                var roads = $"road_2d_lines_{sid}.json";
                File.Copy(Path.Combine(root, "..", "data", "assets", "map", "nav_exp", roads), Path.Combine(folder, roads), true);
            }
            var mesh = NavMeshPack.Bundled(folder, id) ?? throw new InvalidDataException(id);
            var atlas = new AtlasInfo(id);
            var planner = new GroundPlanner(atlas, new Route("check","check",id,"1",1,[],Purpose:RoutePurpose.Mixed),mesh);
            List<(WorldPoint, WorldPoint)> walls = [], roads2D = [];
            mesh.AddGroundLines(atlas, walls, roads2D);
            if (planner.Layers == null || roads2D.Count == 0 || !mesh.HasGraphOverlay ||
                mesh.LocalSurface(atlas, default) == null) throw new InvalidDataException(id);
            Console.WriteLine($"{id}: {mesh.GridWidth} cells per side, {walls.Count} walls, {roads2D.Count} road segments");
            Audit(Path.Combine(folder, "..", "routes", id), atlas, mesh);
            if (sid == 100)
            {
                if (!mesh.WalkHeights(atlas,new(1412.8,1181)).SequenceEqual(new[]{105.4,138.9}))
                    throw new InvalidDataException("Bridge");
                CheckGroundExit(atlas, mesh, planner.Layers);
                continue;
            }
            foreach (var (x,y) in new[] {(223,826),(409,1202),(1080,1021),(1237,1559)})
            {
                var from = mesh.SceneToWorld(atlas,new(x,y));
                var to = mesh.SceneToWorld(atlas,new(x+36,y));
                var path = planner.Layers.Find(from,to,2,null,default,false);
                if (path.Length < 2) throw new InvalidDataException($"Felis {x},{y}");
                Console.WriteLine($"Felis {x},{y}: {path.Length} points");
            }
        }
    }
    private static void CheckGroundExit(AtlasInfo atlas, NavMeshPack mesh, GroundLayers layers)
    {
        WorldPoint At(int x, int z) => mesh.SceneToWorld(atlas, new(x, z));
        var start = At(-301, 51);
        var goal = At(-298, 64);
        var target = new Waypoint(goal.X, goal.Y);
        foreach (bool tracked in new[] { true, false })
        {
            layers.Target(true, null);
            if (tracked) layers.TrackGround(At(-300, 60));
            layers.TrackGround(start);
            if (layers.Find(start, goal, 3, null, default, true).Length > 1) continue;
            if (layers.Exit(start, target, default, out var mode) is not { } step ||
                mode != (tracked ? "rejoin" : "down") || step != At(-299, 51) ||
                !layers.Rejoined(step, step) || layers.Find(step, goal, 3, null, default, true).Length < 2)
                throw new InvalidDataException("Sprout ground under overhang");
        }
    }

    private static void Audit(string directory, AtlasInfo atlas, NavMeshPack mesh)
    {
        using var data = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "..", "..", "kibo", "v1", $"relief-{atlas.Id}.json")));
        var nodes = data.RootElement.GetProperty("teleports").Deserialize<KiboSite[]>(JsonFile.Options)!;
        var bosses = data.RootElement.GetProperty("bossStarts").Deserialize<KiboSite[]>(JsonFile.Options)!;
        var flight = new FlightTerrain(atlas, mesh, mesh.Layers!, nodes, bosses);
        if (mesh.SceneId == 100)
        {
            var first = JsonFile.Read<Route>(Path.Combine(directory, "009.json")).Points[0];
            var stale = new FlightTerrain(atlas, mesh, mesh.Layers!, nodes,
                bosses.Select(b => b with { LandingAltitude = -1000 }).ToArray());
            var singleFloorStart = JsonFile.Read<Route>(Path.Combine(directory, "007.json")).Points[0];
            if (flight.DepartureOrigin(first) != 101.5 || flight.Origin(first.Position, null) != null ||
                stale.DepartureOrigin(first) != null || stale.DepartureOrigin(singleFloorStart) != 106.6 ||
                flight.Origin(first.Position, 104) != null ||
                flight.DepartureOrigin(first with { BossName = null }) != null ||
                flight.DepartureOrigin(first with { Teleport = first.Position }) != null ||
                flight.DepartureOrigin(first with { Y = first.Y - 8 }) != null)
                throw new InvalidDataException("Sprout 009 must use only the matching lower boss landing");
            foreach (var point in new WorldPoint[] { new(332.2, 852), new(332.2, 853.3) })
            {
                if (!flight.PinCandidates(point, null).Any() || flight.PinCandidates(point, null, initial: true).Any())
                    throw new InvalidDataException("Sprout 009 overhead flags cannot establish the initial datum");
            }
            var lake = new Cell(-1036, -784);
            if (flight.PinAt(lake) is not { Water: true, Height: 101.3 } || flight.Landing(lake) != null ||
                flight.Landing(new(-724, 98)) is not { Water: true, Height: 101.4 } ||
                flight.PinCandidates(new(1175.7366237, 1407.00013377), null).First().Pad.Height > 131.6 ||
                !flight.PinCandidates(new(1175.7366237, 1407.00013377), null, initial: true).Any() ||
                flight.PinAt(new(-1018, 770))?.Height != 221.8 || flight.PinAt(new(-868, -334))?.Height != 223.9)
                throw new InvalidDataException("Sprout marker surfaces below, between and above platforms");
        }
        else
        {
            var lake = new Cell(431, 1221);
            var tower = flight.World(300, 798);
            var pond = flight.World(-648, -12);
            if (flight.PinAt(lake) is not { Water: true, Height: 241.2 } ||
                flight.Landing(lake) is not { Water: true, Height: 241.2 } ||
                flight.Landing(flight.CellAt(pond)) is not { Water: true, Height: 218 } ||
                !flight.CanAdjust(pond, 223.7, 248) || flight.Walk(pond, flight.World(-647, -12)) ||
                !flight.PinCandidates(flight.World(lake.X, lake.Z), null).First().InPlace ||
                flight.PinAt(flight.CellAt(tower))?.Height != 447.6 || flight.Floor(tower) != 241.3 ||
                flight.PinCandidates(tower, 271.3).First().Pad.Height > 244.3)
                throw new InvalidDataException("Felis marker height and independent lower bound");
        }
        int bypass = 0, tall = 0, single = 0, multi = 0, total = 0, empty = 0, blocked = 0, stacked = 0, ground = 0, obstacle = 0, tree = 0, clipped = 0, wall = 0;
        foreach (var file in Directory.GetFiles(directory, "???.json").Order())
        {
            var start = JsonFile.Read<Route>(file).Points[0];
            var origin = flight.DepartureOrigin(start);
            if (!string.IsNullOrWhiteSpace(start.BossName))
                Console.WriteLine($"{atlas.Id} {Path.GetFileNameWithoutExtension(file)} boss origin={origin:F3} layers={string.Join(',', mesh.WalkHeights(atlas, start.Position))}");
            else
            {
                var site = nodes.FirstOrDefault(n => start.Teleport is { } tp && tp.DistanceTo(new(n.X * atlas.MetersPerPixel, n.Y * atlas.MetersPerPixel)) <= 1);
                var z = site?.Landing is { } pad && start.Position.DistanceTo(new(pad.X * atlas.MetersPerPixel, pad.Y * atlas.MetersPerPixel)) < 2 ? site.LandingAltitude : null;
                if (origin != flight.Origin(start.Position, z)) throw new InvalidDataException($"Changed ordinary origin {file}");
            }
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(file));
            int index = 0;
            foreach (var p in doc.RootElement.GetProperty("points").EnumerateArray())
            {
                index++; total++;
                WorldPoint world = new(p.GetProperty("x").GetDouble(), p.GetProperty("y").GetDouble());
                var t = mesh.TerrainAt(atlas, world, mesh.Layers!);
                int count = t.Layers.Where(l => l.Kind >= 3).Select(l => l.Dm).Distinct().Count();
                if (t.Layers.Length == 0) empty++;
                else if (count == 0) blocked++;
                if (count > 1) stacked++;
                if (t.Obstacle - t.Ground > 35) tall++;
                if (!mesh.TryGroundHeight(atlas, world, out _))
                {
                    ground++;
                    if (count == 1) single++;
                    if (count > 1) multi++;
                }
                if (t.Obstacle == null) obstacle++;
                if (t.TreeTop != null) tree++;
                if (t.FlightTop is double top)
                {
                    var s = flight.SceneAt(world);
                    var end = flight.World(s.X+24, s.Y);
                    var line = flight.Bypass(world, end, top+12, block: null);
                    if (line != null)
                    {
                        if (line[0] != world || line[^1] != end) throw new InvalidDataException("bypass endpoints");
                        for (int j=1; j<line.Length; j++)
                        {
                            int countSteps = (int)Math.Ceiling(flight.Distance(line[j-1],line[j])*2);
                            for (int k=0; k<=countSteps; k++)
                            {
                                var sample = Geometry.Lerp(line[j-1],line[j], k/(double)Math.Max(1,countSteps));
                                if (!(mesh.TerrainAt(atlas,sample,mesh.Layers!).FlightTop <= top+6))
                                    throw new InvalidDataException($"bypass clearance {file}/{index}");
                            }
                        }
                        bypass++;
                    }
                }
                if (t.Clipped) clipped++;
                if (t.Wall) wall++;
                if (t.Ground == null)
                    Console.WriteLine($"{Path.GetFileNameWithoutExtension(file)}/{index} {world.X:F1},{world.Y:F1} layers={t.Layers.Length} walk={count} ground={t.Ground:F1} obs={t.Obstacle:F1} wall={t.Wall} clipped={t.Clipped}");
            }
        }
        Console.WriteLine($"points={total} bypass={bypass} empty={empty} nonwalk={blocked} stacked={stacked} missingGround={ground} single={single} multi={multi} unresolved={ground-single-multi} missingObstacle={obstacle} tree={tree} tall={tall} clipped={clipped} wall={wall}");
    }
}
