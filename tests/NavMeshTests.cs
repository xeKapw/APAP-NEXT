using System.Buffers.Binary;
using System.IO.Compression;
using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void NavMesh()
    {
        // Build a synthetic 40x40 (cell = 2m) APNV pack covering [0..80m] in world space.
        const int gw = 40;
        const float cell = 2f;
        const float xmin = -40f;
        const float zmin = -40f;
        const double scale = 2.0; // 2 px/m
        var atlas = new AtlasInfo("sprout-valley", "1", 400, 400, 0.5, HasImage: true);

        byte[] tags = new byte[gw * gw]; // default 0 = ground
        ushort[] gq = new ushort[gw * gw];
        ushort[] oq = new ushort[gw * gw];
        Array.Fill(gq, (ushort)100); // flat ground at 10.0m (gMin=0, gStep=0.1)
        Array.Fill(oq, (ushort)65535); // no obstacle

        // Vertical blocked wall across col = 20, rows 0..32 (leaving a gap at rows 33..39).
        for (int r = 0; r <= 32; r++) tags[r * gw + 20] = 255;
        // Road strip along row 36 from col 5..35.
        for (int c = 5; c <= 35; c++) tags[36 * gw + c] = 4;
        // Cliff step at row 10, col 10 (+5m jump: q=150 -> 15.0m).
        gq[10 * gw + 10] = 150;
        oq[10 * gw + 10] = 200; // obstacle top = 20.0m

        // One tree at (row=25, col=10) -> wx = -40 + 10*2 = -20, wz = -40 + 25*2 = 10 -> mx=-40, my=20.
        float[] tree = [-40f, 10f, 20f, 4f, 25f];

        byte[] apnv = BuildSyntheticApnv(100, gw, cell, xmin, zmin, 0f, 0.1f, 0f, 0.1f, tags, gq, oq, [tree]);
        byte[] apgr = BuildSyntheticApgr(100, gw, cell, xmin, zmin,
            roadPts: [(-10f, 10f, -10f), (10f, 10f, -10f)], // row=15, col=15..25
            gatePts: [(-14f, -14f), (-14f, -4f)]);          // air wall along col=13

        var mesh = NavMeshPack.Parse("sprout-valley", apnv, scale, 0, 0, apgr);
        var levels = new LayerGrid(_ => Enumerable.Repeat<Layer[]>([new(1650, 3, 0), new(1980, 3, 0)],
            Cell.TileSize * Cell.TileSize).ToArray());
        Check(FlightClearance.Top(atlas, mesh, levels, new(0, 0)) == 198, "upper deck bounds air clearance");
        Check(FlightClearance.Top(atlas, mesh, levels, new(-14, -10)) == null, "no flight through air walls");
        Check(Cell.Nearest(new(2.5, -1.5)) == new Cell(3, -1), "half metre matches map");
        Check(new TerrainColumn([], 10, 15, 25, false).FlightTop == 25, "tree overrides low obstacle");
        Check(new TerrainColumn([], 10, 45, null, false).FlightTop == null, "clipped roof unknown");
        Check(new TerrainColumn([new(1650, 3, 0)], null, null, null, false).FlightTop == null,
            "walk layer alone cannot certify air clearance");
        Check(new TerrainColumn([], 10, 80, null, false, true).FlightTop == 80, "full collision ceiling above 35m");
        Check(FlightClearance.Preview(new(0, 0), new(12, 0), 20, c => c.X == 6 ? 17 : 0, true) == null,
            "horizontal planning never silently climbs");
        Check(!new TerrainColumn([new(1645, 3, 0), new(2009, 3, 0)], 201, 202, null, false, true)
            .BlocksCruise(174), "upper deck alone cannot force a detour underneath");
        Check(!new TerrainColumn([], 198, 198, 206.3f, false, true).BlocksCruise(206.7),
            "do not steer around a nearby lower treetop");
        Check(new TerrainColumn([], 198, 198, 206.3f, false, true).BlocksCruise(205),
            "tree crossing cruise altitude triggers bypass");
        Check(!new TerrainColumn([new(2066, 3, 0)], 248, 204, null, false, true).BlocksCruise(247),
            "003 stale ground peak alone cannot trigger a detour");
        Check(new TerrainColumn([], 203, 204, null, false, true).BlocksCruise(201),
            "solid rising terrain triggers bypass");
        var low = new TerrainColumn([new(100, 3, 0)], 10, 10, null, false, true);
        var high = new TerrainColumn([new(300, 3, 0)], 30, 30, null, false, true);
        var cliff = new TerrainColumn([], null, 42, null, false, true);
        Check(FlightClearance.Uphill(16, 100, (t, _) => t < .8 ? low : high) is { Stop: 0, Moving: 20 } &&
            FlightClearance.Uphill(16, 100, (t, side) => t == .2 && side == 1 ? cliff : t < .8 ? low : high)
                is { Stop: 25, Moving: 7 }, "side clearance and an early cliff reserve stationary height before forward lift");
        Check(FlightClearance.Uphill(16, 100, (_, _) => low) == null &&
            FlightClearance.Uphill(16, 100, (t, _) => t < .8 ? low : high with { Layers = [] }) == null,
            "no auto climb on level terrain or with an unknown destination");
        foreach (var obstruction in new[] { cliff with { Wall = true }, cliff with { Obstacle = null },
            cliff with { FullRange = false }, cliff with { TreeTop = 68 },
            low with { Layers = [new(100, 3, 0), new(300, 3, 0)] } })
            Check(FlightClearance.Uphill(16, 100, (t, _) => t == .5 ? obstruction : t < .8 ? low : high) == null,
                "walls, unknown cells, high canopies and multiple decks veto an inferred climb");
        var blocked = FlightBlock.Ahead(new(0, 0), new(60, 0), 1);
        Check(blocked is { Center: { X: 7, Z: 0 }, Radius: 4 } &&
            FlightBlock.Ahead(new(0, 0), new(60, 0), 2) is { Radius: 6 } &&
            FlightBlock.Ahead(new(0, 0), new(8, 0), 1) == null,
            "a new local exclusion must leave room for takeoff and arrival");
        var detour = FlightClearance.Preview(new(0, 0), new(60, 0), FlightHeight.GroundRise, _ => 0, true, blocked);
        Check(detour is { Count: > 2 } && detour[^1].Point == new Cell(24, 0) &&
            detour.All(s => s.Rise == 0 && !blocked!.Value.Covers(s.Point)) &&
            detour.Any(s => Math.Abs(s.Point.Z) >= 6), "a measured stall can route around uncharted obstacles at takeoff height");
        Check(FlightClearance.Preview(new(0, 0), new(60, 0), 4, _ => 0, true, blocked) == null &&
            FlightClearance.Preview(new(0, 0), new(60, 0), 5.7, c => c.X == 5 ? null : 0, true, blocked) == null &&
            FlightClearance.Preview(new(0, 0), new(60, 0), 5.7, c => c.X == 5 ? 4 : 0, true, blocked) == null &&
            FlightClearance.Preview(new(0, 0), new(60, 0), 5.7, _ => 0, true) == null,
            "recovery cannot cross unknown or high terrain or affect the next leg");
        var climb = FlightClearance.Preview(new(0, 0), new(12, 0), 20, c => c.X == 6 ? 17 : 0);
        Check(climb != null && climb.Max(s => s.Rise) == 3 && climb[^1].Rise == 0, "rise over ridge and rejoin");
        var side = FlightClearance.Preview(new(0, 0), new(12, 0), 20, c => c.X == 6 && Math.Abs(c.Z) < 2 ? 90 : 0);
        Check(side != null && side.Any(s => Math.Abs(s.Point.Z) >= 3), "bypass tall column");
        Check(FlightClearance.Preview(new(0, 0), new(12, 0), 20, c => c.X == 6 ? null : 0) == null,
            "unknown barrier remains impassable");
        Check(FlightClearance.Preview(new(0, 0), new(12, 0), 20, _ => 0) == null, "keep clear leg unchanged");
        Check(mesh.TreeTop(atlas, mesh.CellToWorld(atlas, 25, 10)) == 25 &&
            mesh.TreeTop(atlas, mesh.CellToWorld(atlas, 20, 10)) == null, "tree top bounded by local radius");
        LayerLinks(atlas, mesh);
        Check(mesh.SceneId == 100 && mesh.GridWidth == gw && mesh.TreeCount == 1 && mesh.HasGraphOverlay, "navmesh metadata decoded");

        var start = mesh.CellToWorld(atlas, 20, 10);
        var goal = mesh.CellToWorld(atlas, 20, 30);
        Check(mesh.TryWorldToCell(atlas, start, out int sr, out int sc) && sr == 20 && sc == 10, "world-to-cell round trip");
        Check(mesh.IsWalkable(atlas, start) && mesh.IsWalkable(atlas, goal), "ground cells walkable");
        Check(!mesh.IsWalkable(atlas, mesh.CellToWorld(atlas, 20, 20)), "blocked wall cell rejected");
        Check(!mesh.IsWalkable(atlas, mesh.CellToWorld(atlas, 25, 10)), "off-road tree trunk blocked");
        Check(mesh.IsRoad(atlas, mesh.CellToWorld(atlas, 36, 20)), "APNV road tag detected");
        Check(mesh.IsRoad(atlas, mesh.CellToWorld(atlas, 15, 18)), "APGR road polyline rasterized");
        Check(!mesh.IsWalkable(atlas, mesh.CellToWorld(atlas, 15, 13)), "APGR air-wall blocks ground");
        Check(mesh.StepCostMultiplier(atlas, mesh.CellToWorld(atlas, 36, 20)) < 0.7, "road lowers step cost");

        var cliffBase = mesh.CellToWorld(atlas, 10, 9);
        var cliffTop = mesh.CellToWorld(atlas, 10, 10);
        Check(mesh.TryGroundHeight(atlas, cliffTop, out float gh) && Math.Abs(gh - 15f) < 0.05f, "ground height decoded");
        Check(mesh.TryObstacleHeight(atlas, cliffTop, out float oh) && Math.Abs(oh - 20f) < 0.05f, "obstacle height decoded");
        Check(!mesh.SegmentWalkable(atlas, cliffBase, cliffTop), "cliff height jump blocked");

        // GroundPlanner with NavMesh detours around the vertical mesh wall through the gap at rows 33..39.
        var groundRoute = new Route("g", "ground", atlas.Id, atlas.Version, 1,
            [new(start.X, start.Y), new(goal.X, goal.Y)]);
        var planner = new GroundPlanner(atlas, groundRoute, mesh);
        var path = planner.Plan(groundRoute).Legs.Single().Path;
        Check(path.Length >= 3, "ground planner detours around mesh wall");
        for (int i = 1; i < path.Length; i++)
            Check(mesh.SegmentWalkable(atlas, path[i - 1], path[i]), "every planned ground leg stays walkable");

        // Flight route across the same blocked mesh wall must NOT be blocked by ground NavMesh.
        var flightRoute = new Route("f", "flight", atlas.Id, atlas.Version, 1,
            [new(start.X, start.Y, WaypointKind.Takeoff), new(goal.X, goal.Y, Travel: Travel.Air)], Flight: true);
        var flightPlan = new GroundPlanner(atlas, flightRoute, mesh).Plan(flightRoute);
        Check(flightPlan.Legs.Length == 1 && !flightPlan.Legs[0].Gap && flightPlan.Legs[0].Path.Length == 2,
            "flight legs ignore ground mesh walls");

        var flight = new GroundPlanner(atlas, flightRoute with { Roads = [[cliffBase, cliffTop]] }, mesh);
        var wall = mesh.CellToWorld(atlas, 20, 20);
        Check(flight.Find(start, goal, obstructions: [wall]).SequenceEqual([start, goal]),
            "live flight rejoin ignores ground obstruction, roads and mesh wall");
        Check(flight.Find(wall, goal).SequenceEqual([wall, goal]) && flight.Find(start, wall).SequenceEqual([start, wall]),
            "airborne endpoints above blocked terrain stay at their exact coordinates");
        WorldPoint[] fence = [new(wall.X - 1, wall.Y - 5), new(wall.X + 1, wall.Y - 5),
            new(wall.X + 1, wall.Y + 5), new(wall.X - 1, wall.Y + 5)];
        var fenced = new GroundPlanner(atlas, flightRoute with { Fences = [fence] }, mesh);
        Check(fenced.Find(start, goal).Length == 0 && fenced.Find(start, wall).Length == 0,
            "flight still respects explicit exclusion zones");
        Check(flight.Find(start, new(-1, -1)).Length == 0, "flight cannot leave the atlas");
        FelisNavigation();

        // Corrupt header rejected cleanly.
        bool rejected = false;
        try { NavMeshPack.Parse("sprout-valley", new byte[32]); }
        catch (DataError ex) when (ex.Key == "nav.meshInvalid") { rejected = true; }
        Check(rejected, "corrupt APNV rejected");
        Check(NavMeshPack.TryLoadForMap(Path.Combine(Path.GetTempPath(), "apap-nonexistent-" + Guid.NewGuid().ToString("N")), "felis") == null,
            "missing local mesh returns null");
    }

    private static void FelisNavigation()
    {
        var atlas = new AtlasInfo("felis", "1", 8192, 8192, .256348, HasImage: true);
        WorldPoint At(double x, double z) =>
            new((4096 + (x - 600) * 3.2768) * .256348, (4096 - (z - 600) * 3.2768) * .256348);
        byte[] tags = new byte[1600];
        tags[20 * 40 + 36] = 255;
        var terrain = BuildSyntheticApnv(101, 40, 2, 560, 560, 0, .1f, 0, .1f, tags,
            Enumerable.Repeat((ushort)2467, 1600).ToArray(), new ushort[1600], []);
        var graph = BuildSyntheticApgr(101, 40, 2, 560, 560,
            [(580, 246, 610), (620, 249, 610)], [(604, 590), (604, 650), (660, 650)],
            [(578, 231, 588, 2, 0)]);
        var mesh = NavMeshPack.Parse("felis", terrain, graph);
        Check(mesh.IsRoad(atlas, At(584, 610)) && !mesh.IsRoad(atlas, At(584, 590)),
            "Felis roads use scene XZ, north up and nonzero origin");
        Check(mesh.StepCostMultiplier(atlas, At(578, 588)) > 2, "micro obstacles ignore elevation for horizontal placement");
        Check(!mesh.IsWalkable(atlas, At(604, 620)) && !mesh.IsWalkable(atlas, At(604, 638)),
            "an air wall leaving the mesh blocks cells up to its edge");
        mesh.ReadRoads("[{\"pts\":[[20,35,245],[45,48,248]]}]"u8.ToArray());
        List<(WorldPoint A, WorldPoint B)> walls = [], roads = [];
        mesh.AddGroundLines(atlas, walls, roads);
        Check(walls.Count == 2 && walls[0].A == At(604, 590) && walls[1].B == At(660, 650),
            "continuous walls retain off-grid ends");
        Check(roads.Count == 1 && roads[0].A == new WorldPoint(4116 * .256348, 4061 * .256348),
            "sketched roads use centre-relative pixels without applying the scene transform twice");

        var start = At(596, 598);
        var goal = At(614, 598);
        var route = new Route("g", "g", atlas.Id, atlas.Version, 1, [new(start.X, start.Y), new(goal.X, goal.Y)]);
        var planner = new GroundPlanner(atlas, route, mesh);
        bool ClearPath(WorldPoint[] path) => path.Length >= 3 && path.Zip(path.Skip(1), planner.Clear).All(ok => ok);
        Check(!planner.Clear(start, goal) && ClearPath(planner.Find(start, goal)), "Felis ground detours around walls");
        Check(ClearPath(planner.Find(At(604.5, 598), start)), "near-wall snapping stays on the original side");
        Check(planner.Find(At(604, 598), start).Length == 0, "snapping cannot bypass a wall at the endpoint");
        Check(!planner.Clear(At(654, 645), At(654, 656)) && ClearPath(planner.Find(At(654, 645), At(654, 656))),
            "ground detours around off-grid wall sections");
        Check(!mesh.CheckSegment(atlas, At(624, 600), At(644, 600), true, true) &&
            !mesh.CheckSegment(atlas, At(644, 600), At(624, 600), false, true),
            "mixed segments still check the covered terrain in either direction");
        Check(new GroundPlanner(atlas, route with { Flight = true }, mesh).Find(start, goal).SequenceEqual([start, goal]),
            "Felis air travel ignores ground-only walls and roads");
        var across = NavMeshPack.Parse("felis", terrain, BuildSyntheticApgr(101, 40, 2, 560, 560,
            [], [(604, 550), (604, 650)]));
        Check(!across.IsWalkable(atlas, At(604, 600)) && new GroundPlanner(atlas, route, across).Find(start, goal).Length == 0,
            "walls spanning the mesh cannot be bypassed via unexplored terrain");
        bool Reject(string id)
        {
            try { _ = NavMeshPack.Parse(id, terrain, BuildSyntheticApgr(100, 40, 2, 560, 560, [], [])); }
            catch (DataError ex) when (ex.Key == "nav.meshInvalid") { return true; }
            return false;
        }
        Check(Reject("sprout-valley") && Reject("felis"), "mesh and overlay scene IDs must both match the atlas");
    }

    private static byte[] BuildSyntheticApnv(
        ushort sceneId, ushort gw, float cell, float xmin, float zmin,
        float gMin, float gStep, float oMin, float oStep,
        byte[] tags, ushort[] gq, ushort[] oq, float[][] trees)
    {
        using var raw = new MemoryStream();
        using (var w = new BinaryWriter(raw, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write(gw);
            w.Write((ushort)Math.Round(cell * 1000f));
            w.Write((ushort)0); // fw
            w.Write((ushort)0); // fcell_mm
            w.Write(xmin);
            w.Write(zmin);
            w.Write((ushort)0); // reserved
            w.Write(0f); // fx0
            w.Write(0f); // fz0
            w.Write((ushort)0); // n_vs
            w.Write((ushort)0); // n_ts
            w.Write(gMin);
            w.Write(gStep);
            w.Write(oMin);
            w.Write(oStep);
            w.Write(0f); // fh_min
            w.Write(1f); // fh_step
            w.Write(0u); // n_verts
            w.Write(0u); // n_tris
            w.Write(0u); // n_inst
            w.Write((uint)trees.Length);
            w.Write(0u); // raw_total
            w.Write(0u); // total_tris
            w.Write(tags);
            foreach (ushort v in gq) w.Write(v);
            foreach (ushort v in oq) w.Write(v);
            foreach (var t in trees) foreach (float f in t) w.Write(f);
        }
        byte[] rawBytes = raw.ToArray();
        byte[] comp;
        using (var ms = new MemoryStream())
        {
            using (var z = new ZLibStream(ms, CompressionLevel.Fastest, leaveOpen: true))
                z.Write(rawBytes);
            comp = ms.ToArray();
        }
        byte[] header = new byte[16];
        header[0] = (byte)'A'; header[1] = (byte)'P'; header[2] = (byte)'N'; header[3] = (byte)'V';
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6, 2), sceneId);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8, 4), (uint)rawBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12, 4), (uint)comp.Length);
        return [.. header, .. comp];
    }

    private static byte[] BuildSyntheticApgr(
        uint sceneId, int gw, float cell, float xmin, float zmin,
        (float X, float Elevation, float Z)[] roadPts, (float X, float Z)[] gatePts,
        (float X, float Elevation, float Z, float Radius, float Kind)[]? obstacles = null)
    {
        using var raw = new MemoryStream();
        using (var w = new BinaryWriter(raw, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write(sceneId);
            w.Write(xmin);
            w.Write(zmin);
            w.Write(cell);
            w.Write((float)gw);
            w.Write(1u); // n_roads
            w.Write((byte)0);
            w.Write((ushort)roadPts.Length);
            foreach (var (x, elevation, z) in roadPts) { w.Write(x); w.Write(elevation); w.Write(z); }
            w.Write((uint)(obstacles?.Length ?? 0));
            foreach (var (x, elevation, z, radius, kind) in obstacles ?? [])
            {
                w.Write(x); w.Write(elevation); w.Write(z); w.Write(radius); w.Write(kind);
            }
            w.Write(1u); // n_gates
            w.Write((byte)0);
            w.Write((ushort)gatePts.Length);
            foreach (var (x, z) in gatePts) { w.Write(x); w.Write(z); }
        }
        byte[] comp;
        using (var ms = new MemoryStream())
        {
            using (var z = new ZLibStream(ms, CompressionLevel.Fastest, leaveOpen: true))
                z.Write(raw.ToArray());
            comp = ms.ToArray();
        }
        byte[] header = new byte[8];
        header[0] = (byte)'A'; header[1] = (byte)'P'; header[2] = (byte)'G'; header[3] = (byte)'R';
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6, 2), 0);
        return [.. header, .. comp];
    }
}
