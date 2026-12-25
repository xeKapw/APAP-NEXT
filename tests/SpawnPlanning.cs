using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void SpawnPlanning(AtlasInfo atlas, NavMeshPack mesh)
    {
        WorldPoint At(int x) => mesh.SceneToWorld(atlas, new(x, 6));
        double scale = atlas.MetersPerPixel;
        WorldPoint Pixels(int x) => new(At(x).X / scale, At(x).Y / scale);
        KiboSite boss = new("boss", "boss", "", "boss", Pixels(30).X, Pixels(30).Y, 1, true,
            null, [], Pixels(3), 10);
        KiboSite node = boss with { Id = "node", Kind = "tp", Landing = Pixels(0) };
        KiboSite minor = boss with { Id = "minor", Teleportable = false };
        var starts = SpawnRoute.Departures(atlas, [node, boss, minor, boss with { Landing = null }], At(5), null);
        Check(starts.Length == 2 && starts[0].BossName == "boss" && starts[0].Position == At(3) &&
            starts[0].Teleport == At(30) && starts[0].Height == 10 && starts[0].BossLocale == "zh-CN",
            "rank starts by landing and keep a separate panel pin and locale");
        Check(SpawnRoute.Departures(atlas, [node, boss], At(5), "node") is [{ BossName: null }] &&
            SpawnRoute.Departures(atlas, [node, minor], At(5), "minor").Length == 0,
            "explicit origin must be a known teleportable choice");

        var grid = new LayerGrid(_ => Enumerable.Repeat<Layer[]>([new(100, 3, 0x11111111)],
            Cell.TileSize * Cell.TileSize).ToArray());
        var ground = new GroundLayers(atlas, mesh, grid, (_, _) => true, _ => false);
        Waypoint Stop(int x) => new(At(x).X, At(x).Y, PointId: $"p{x}",
            Station: new(30, 0, Mode: "normal", Combat: "normal", Search: "sweep"));
        var route = new Route("", "test", atlas.Id, atlas.Version, 0, [starts[0], Stop(25), Stop(6)],
            Purpose: RoutePurpose.Mixed, FarmVersion: 1);
        var ranked = SpawnRoute.Connect(route, starts, ground, 1, default, nearest: true);
        Check(ranked.Points[0] == starts[0] && ranked.Points[1] == Stop(6) && route.Points[1] == Stop(25),
            "use actual landing instead of the icon or first click without mutating the input");
        var pair = route with { Points = [starts[0], Stop(25), Stop(1)] };
        var alternate = SpawnRoute.Connect(pair, starts, ground, 1, default, nearest: true);
        Check(alternate.Points[0] == starts[1] && alternate.Points[1] == Stop(1),
            "all selected sites compete for the initial teleport");
        var first = Stop(10) with { Interaction = "a" };
        var close = Stop(16) with { Interaction = "a、b" };
        var far = Stop(26);
        var picks = route with { Points = [starts[0], far, first, close] };
        var compact = SpawnRoute.Connect(picks, starts, ground, 1, default, nearest: true, merge: true);
        Check(compact.Points is [_, { Interaction: "a、b", PointId: "p10" }, { PointId: "p26" }],
            "merge nearby spawns without daisy chaining distant endpoints or losing species");
        var manual = picks with { Points = [starts[0], first, Stop(40), close] };
        Check(SpawnRoute.Connect(manual, starts, ground, 1, default, merge: true).Points.SequenceEqual(manual.Points) &&
            SpawnRoute.Connect(picks, starts, ground, 1, default, nearest: true).Points.Length == 4,
            "manual order never merges across a visit and disabling grouping retains every stop");
        var leader = Stop(12) with { Station = first.Station! with { Mode = "boss" } };
        var group = route with { Points = [starts[0], first, leader, close, Stop(14)] };
        Check(SpawnRoute.Connect(group, starts, ground, 1, default, true, bosses: [leader.Position], merge: true)
            .Points is [_, { Interaction: "a、b" }, { Station.Mode: "boss" }],
            "one common search can cover three ordinary sites while a boss keeps its own visit");
        var divided = new GroundLayers(atlas, mesh, grid, (a,b) => (a.X < At(13).X) == (b.X < At(13).X), _ => false);
        Check(!divided.ShareSpawn(first.Position, close.Position), "do not combine searches across a barrier");
        var auto = new SpawnFlight(atlas, mesh, grid, ground, route, false, null);
        var air = new SpawnFlight(atlas, mesh, grid, ground, route, true, null);
        Check(!auto.FlyFirst(starts[0], Stop(25)) && auto.Detour(starts[0], Stop(25), [At(3), At(25)], 10, 30),
            "short direct walks stay on foot unless a significant elevation change warrants flight");
        var generated = SpawnRoute.Connect(route, starts, ground, 1, default, flight: air).Checked(atlas);
        Check(generated.PreviewReason() == null && generated.Points.Length == 3 &&
            generated.Points[0].Actions is [{ Kind: "ascend", Mode: AltitudeMode.Stop }] &&
            generated.Points[1].Travel == Travel.Air && generated.Points[2].Travel == Travel.Air,
            "compile a shared flight to editable mixed-route commands");
        Check(MixedRoute.Steps(generated, 1).Select(s => s.Kind).SequenceEqual(
            ["air", "dismount", "sweep", "normal", "takeoff", "ascend"]),
            "visit between flights lands before fighting and leaves after combat");
        var blocked = route with { Fences = [[new(At(3).X-1, At(3).Y-1), new(At(3).X+1, At(3).Y-1),
            new(At(3).X, At(3).Y+1)]] };
        Check(new SpawnFlight(atlas, mesh, grid, ground, blocked, true, null)
            .TryPlan(starts[0], Stop(25), 10, default) == null, "air preference cannot bypass a forbidden launch area");
    }
}
