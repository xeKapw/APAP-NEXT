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
            Station: new(30, 0, 0, Mode: "normal", Combat: "normal", Search: "sweep"));
        var route = new Route("", "test", atlas.Id, atlas.Version, 0, [starts[0], Stop(25), Stop(6)],
            Purpose: RoutePurpose.Mixed, FarmVersion: 1);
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
        var limited = route with { Boundary = blocked.Fences![0] };
        Check(new SpawnFlight(atlas, mesh, grid, ground, limited, true, null)
            .TryPlan(starts[0], Stop(25), 10, default) == null, "automatic flight cannot land outside a route boundary");
    }
}
