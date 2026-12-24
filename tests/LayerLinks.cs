using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void LayerLinks(AtlasInfo atlas, NavMeshPack mesh)
    {
        SpawnPlanning(atlas, mesh);
        // The third surface becomes the second and then the only one across a tile seam.
        var grid = new LayerGrid(key =>
        {
            var data = Enumerable.Repeat(Array.Empty<Layer>(), Cell.TileSize * Cell.TileSize).ToArray();
            if (key == new Cell(-1, 0))
                data[Cell.TileSize - 1] = [new(100, 3, 1), new(200, 3, 0), new(300, 3, 2)];
            if (key == new Cell(0, 0))
            {
                data[0] = [new(100, 3, 0x100), new(301, 3, 0x301)];
                data[1] = [new(302, 3, 0x200)];
            }
            return data;
        });
        Node top = new(new(-1, 0), 2), low = new(new(-1, 0), 0), finish = new(new(1, 0), 0);
        Check(grid.Trace(top, finish.Point) == finish, "layer indices are local across a tile seam");
        Check(grid.Trace(finish, top.Point) == top, "reverse seam resolves the original level");
        Check(grid.Trace(low, finish.Point) == null, "do not bridge nonadjacent surfaces");
        Check(grid.Search(top, finish.Point, n => n == finish, (_, _) => true, default, out var seen).Length == 3 && seen == 0,
            "follow the authored segment first");
        Check(grid.Search(top, low.Point, n => n == low, (_, _) => true, default, out _).Length == 0,
            "same xy cannot change layers without a link");
        Check(grid.Search(top, finish.Point, n => n == finish, (p, q) => q.X < 1, default, out _).Length == 0,
            "hard edge restriction also applies to direct trace");
        Check(new Layer(0, 3, 0xf0000000).Target(7) == 14, "the last direction can address surface fifteen");

        // A lower road continues under a roof. The roof has no link to the road.
        var overlap = new LayerGrid(key =>
        {
            var data = Enumerable.Repeat(Array.Empty<Layer>(), Cell.TileSize * Cell.TileSize).ToArray();
            if (key != new Cell(0, 0)) return data;
            for (int x = 0; x <= 6; x++)
            {
                Layer road = new(1655, 4, x == 6 ? 0x100u : x == 0 ? 1u : 0x101u);
                data[x] = x < 3 ? [road, new(1982, 3, x == 2 ? 0x200u : x == 0 ? 2u : 0x202u)] : [road];
            }
            return data;
        }) { Width = atlas.Width, Height = atlas.Height, MetersPerPixel = atlas.MetersPerPixel };
        Check(overlap.Matches(atlas) && !overlap.Matches(atlas with { MetersPerPixel = .3 }),
            "do not use a layered grid with a different map scale");
        WorldPoint At(int x) => mesh.SceneToWorld(atlas, new(x, 0));
        var layers = new GroundLayers(atlas, mesh, overlap, (_, _) => true, _ => false);
        var start = At(0);
        var goal = At(6);
        Waypoint Station(int x) => new(At(x).X, At(x).Y, Station: new(30, 0, 0, Search: "sweep", Combat: "normal"));
        var pad = new Waypoint(start.X, start.Y, Height: 165.5);
        var picked = new Route("", "test", atlas.Id, atlas.Version, 0, [pad, Station(8), Station(4)],
            Purpose: RoutePurpose.Mixed, FarmVersion: 1);
        var generated = SpawnRoute.Connect(picked, [pad], layers, 1, default);
        Check(generated.Points[1].Position == goal && generated.Points[1].Height == 165.5 &&
            generated.Points[2].Position == At(4), "an unreachable spawn uses the closest connected ground within range");
        Check(layers.Find(start, At(30), 3, null, default, false, 165.5, spawnRadius: 18).Length == 0,
            "a remote spawn stays disconnected rather than silently moving to a different area");
        var blocked = new GroundLayers(atlas, mesh, overlap, (a,b) => b != At(3), _ => false);
        var ordered = picked with { Points = [pad, Station(2), Station(3), Station(0)] };
        var near = SpawnRoute.Connect(ordered with { Points = [.. ordered.Points] }, [pad], blocked, 1, default, true);
        Check(near.Points[1].Position == At(2) && near.Points[2].Position == At(0) && near.Points[3].Position == At(3),
            "prefer the next accessible habitat without dropping a blocked selection or changing the first");
        Check(SpawnRoute.Connect(ordered, [pad], blocked, 1, default).Points[2].Position == At(3),
            "explicit selection order is preserved across a disconnected leg");
        Check(layers.Find(start, goal, 2, null, default, true).SequenceEqual([start, goal]) &&
            layers.CurrentHeight == 165.5 && layers.EndHeight == 165.5,
            "ambiguous landing takes the connected road, not the isolated roof");
        layers.Observe(At(1));
        layers.Target(false, null);
        var roof = new Waypoint(At(2).X, At(2).Y, Height: 198.2);
        Check(!layers.Matches(roof.CenterStop()) &&
            layers.Find(At(1), At(2), 2, null, default, true, goalHeight: roof.Height).Length == 0,
            "a private return cannot change floors within the arrival radius");
        layers.Target(true, null);
        Check(layers.Find(At(1), At(2), 2, null, default, true, goalHeight: roof.Height).Length == 2 &&
            layers.CurrentHeight == 198.2 && layers.Matches(roof),
            "a fresh landing can select the other surface");
        Check(layers.Find(At(1), goal, 2, null, default, true).Length == 0,
            "an observed roof must not fall through to the single-layer road");
        var fenced = new GroundLayers(atlas, mesh, overlap,
            (a,b) => !(a.X < At(3).X && b.X >= At(3).X), _ => false);
        Check(fenced.Find(start, goal, 2, null, default, false).Length == 0,
            "neither a shortcut nor a radius approach can cross a hard fence");
        Check(layers.Find(start, goal, 0, [At(3)], default, false).Length == 0,
            "remembered obstructions also block layered edges");
        Check(layers.Find(start, goal, 0, null, default, false).Length == 2 &&
            layers.CurrentHeight == 198.2, "preview does not overwrite the measured layer");

        var area = new CombatArea(new(start.X, start.Y, Station: new(0, 0, 0)), null, start, 20);
        var chase = new CombatGround(new(atlas, mesh, overlap, (_, _) => true, _ => false), layers);
        var dodge = new CombatGround(null, null);
        Check(dodge.DodgeSide(area with { Radius = 2 }, start, 0, 900, out var blockedBy) == null &&
            blockedBy == "path.range.range", "both dodge directions report the leash limit");
        Check(dodge.DodgeSide(area, start, 0, 900, out _) == "left" &&
            dodge.DodgeSide(area, start, 0, 1000, out _) == "right", "clear dodge follows the lock side");
        CombatMove forward = new(0, 280);
        chase.Reset();
        chase.Observe(At(1), 0);
        Check(chase.Plan(area, At(1), 90, forward, default) == null && layers.CurrentHeight == 198.2,
            "a combat step on the roof cannot continue on the lower road or disturb travel");
        layers.Target(true, null);
        chase.Reset();
        chase.Observe(At(1), 0);
        Check(chase.Plan(area, At(1), 90, forward, default) == null,
            "an ambiguous floor must not silently use the first branch");
        chase.Reset(165.5);
        chase.Observe(At(1), 0);
        Check(chase.Plan(area, At(1), 90, forward, default) == forward,
            "the known lower road allows the original forward pulse");

        // East is blocked at x=2. The only connected path goes around its north end.
        var corner = new LayerGrid(key =>
        {
            var cells = Enumerable.Repeat(Array.Empty<Layer>(), Cell.TileSize * Cell.TileSize).ToArray();
            if (key != default) return cells;
            for (int z = 0; z <= 4; z++)
            for (int x = 0; x <= 6; x++)
                if (x != 2 || z >= 2) cells[z * Cell.TileSize + x] = [new(100, 3, 0x1111)];
            return cells;
        });
        var walk = new CombatGround(new(atlas, mesh, corner, (_, _) => true, _ => false), null);
        walk.Reset();
        walk.Observe(start, 0);
        Check(walk.Plan(area, start, 90, forward, default) is { Side: -1, Detour: true, Ms: 260 },
            "without fences, a wall at the next cell produces one checked left step");
        Check(walk.Plan(area, start, 0, new(1, 260), default) == null,
            "a blocked centring key cannot cause a chase");
        var gate = new WorldPoint[] { new(start.X-1,start.Y-1), new(start.X+1,start.Y-1),
            new(start.X+1,start.Y-1.5), new(start.X-1,start.Y-1.5) };
        Check(walk.Plan(area with { Fences = [gate] }, start, 90, forward, default) == null,
            "a narrow exclusion crossing the only detour closes the path");
        Check(walk.Plan(area with { Radius = 2 }, start, 0, forward, default) == null &&
            walk.Plan(area with { Point = area.Point with { Station = new(0, 0, 2) } }, start, 0, forward, default) == null &&
            walk.Plan(area with { Point = area.Point with { Station = new(0, 2, 0) } }, start, 0, forward, default) == null,
            "leash, hard and soft radius independently constrain an otherwise clear step");
        walk.Health(90, 100);
        walk.Sent(start, 0, forward, 280);
        walk.Observe(start, 379);
        Check(walk.Plan(area, start, 0, forward, default) == forward, "do not infer a collision before settling");
        walk.Observe(start, 380);
        Check(walk.Plan(area, start, 0, forward, default) != forward, "a measured stall blocks the next identical tap");
        walk.Blocked();
        Check(!walk.Stalled, "two failures still leave room for another hit");
        walk.Blocked();
        Check(walk.Stalled, "three failed approaches stop the chase");
        walk.Health(80, 100);
        Check(!walk.Stalled && walk.Plan(area, start, 0, forward, default) == forward,
            "successful damage clears failed steps");
        var north = Geometry.Offset(start, 0, 2);
        for (int i = 0; i < 3; i++)
        {
            walk.Sent(i % 2 == 0 ? start : north, 90, new(i % 2 == 0 ? -1 : 1, 260, true), 1000 + i * 1000);
            walk.Observe(i % 2 == 0 ? north : start, 1100 + i * 1000);
        }
        Check(walk.Stalled, "sideways oscillation alone cannot count as closing the gap");
        walk.Reset();
        walk.Observe(start, 4000);
        Check(!walk.Stalled && walk.Plan(area, start, 0, forward, default) == forward,
            "a new lock discards the old obstruction");
        walk.Blocked();
        walk.Blocked();
        walk.Sent(start, 0, forward, 4300);
        walk.Observe(north, 4400);
        walk.Blocked();
        Check(!walk.Stalled, "measured forward progress clears the failure streak");
        var legacy = new CombatGround(null, null);
        Check(legacy.Plan(area, start, 90, forward, default) == forward &&
            legacy.Plan(area with { Fences = [gate] }, start, 0, forward, default) == null,
            "without a matching grid the old fence rules still apply");
    }
}
