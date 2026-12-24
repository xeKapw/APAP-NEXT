using System.Text.Json;
using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void FlightPlanning()
    {
        var atlas = new AtlasInfo(Width: 3000, Height: 3000, MetersPerPixel: 1);
        Route Line(params double[] xs) => new Route("r", "r", atlas.Id, atlas.Version, 1,
            xs.Select((x, i) => i == 0 ? new Waypoint(x, 0, WaypointKind.Takeoff, Teleport: new(0, 0)) :
                new Waypoint(x, 0, WaypointKind.Pass, Travel: Travel.Air)).ToArray(),
            Flight: true, SpatialVersion: 1) { FlightReference = 900 };
        FlightPlan Plan(double length, Func<double, double> ground) =>
            FlightPlanner.Generate(Line(0, length), atlas, p => ground(p.X), 20)!;

        var json = JsonSerializer.SerializeToNode(Line(0, 96), JsonFile.Options)!.AsObject();
        Check(!json.ContainsKey("flightSurvey"), "ordinary routes omit retired calibration metadata");
        json["flightSurvey"] = false;
        Check(json.Deserialize<Route>(JsonFile.Options)?.FlightReference == 900, "legacy false flag is harmless");
        json["flightSurvey"] = true;
        bool rejected = false;
        try { _ = json.Deserialize<Route>(JsonFile.Options); }
        catch (DataError error) when (error.Key == "route.invalid") { rejected = true; }
        Check(rejected, "legacy calibration routes cannot fall through to regular patrol");
        var conversion = RouteConversion.Read(json.ToJsonString(), atlas.Id, _ => new(atlas, [], []), mixed: true);
        Check(conversion is [{ Route: null, Error: not null }], "reject calibration inputs in mixed imports too");

        // Evaluate the actual saved 900-speed commands, independently of the planner's envelope.
        static double At(FlightPlan plan, double origin, double x)
        {
            double z = origin + Altitude.TakeoffHeight;
            foreach (var p in plan.Route.Points)
            {
                if (p.X > x) break;
                double seconds = p.AltitudeSeconds;
                if (p.AltitudeMode == AltitudeMode.Smooth)
                    seconds = Math.CopySign(Math.Min(Math.Abs(seconds), (x - p.X) / FlightSpeed.ForwardAtReference), seconds);
                z += FlightSpeed.ReferenceMeters(seconds, p.AltitudeMode);
            }
            return z;
        }

        static void Verify(FlightPlan plan, Func<double, double> ground)
        {
            var points = plan.Route.Points;
            Check(points.Zip(points.Skip(1)).All(pair => pair.First.X < pair.Second.X), "passes in flight order");
            Check(points.All(p => p.AltitudeSeconds == 0 || p.AutoHold && p.HoldTarget != null), "generated targets");
            Check(Enumerable.Range(0, (int)points[^1].X + 1).All(x =>
                At(plan, ground(0), x) >= ground(x) + 20 - 1e-5), "sampled route maintains clearance");
        }

        static double Down(double x) => 90 - x / 8;
        static double Up(double x) => x / 8;
        static double Twins(double x) => Math.Max(0, Math.Max(50 - Math.Abs(180 - x) / 2, 56 - Math.Abs(720 - x) / 2));
        var down = Plan(720, Down);
        var up = Plan(720, Up);
        var hills = Plan(960, Twins);
        Verify(down, Down);
        Verify(up, Up);
        Verify(hills, Twins);
        Check(down.Moving > 2 && down.Stops == 1 && At(down, 90, 540) < At(down, 90, 360) - 10 &&
            At(down, 90, 720) < 23, "a long descent is not postponed to a stop at the end");
        Check(up.Moving > 2 && up.Stops == 1 && At(up, 0, 180) < 52 &&
            At(up, 0, 540) > At(up, 0, 360) + 10 && At(up, 0, 720) >= 109.99, "moving climb continues uphill");
        Check(hills.Stops == 1 && At(hills, 0, 480) < 23 && At(hills, 0, 720) > 75.99 &&
            At(hills, 0, 960) < 23, "descend into a broad valley and climb again");
        Check(Plan(600, x => Math.Sin(x / 16) * .8) is { Moving: 0, Stops: 1 } &&
            Plan(200, _ => 0).Route.Points.Length == 2, "ignore small bumps and hollows");
        var ripples = Plan(576, x => 2.4 * Math.Cos(x / 24));
        Verify(ripples, x => 2.4 * Math.Cos(x / 24));
        Check(ripples.Moving == 0 && ripples.Stops == 1, "a 4.8 m ripple band does not alternate holds");
        Check(Plan(96, x => Math.Min(7, Math.Abs(x - 48) / 5)).Moving == 0, "bridge a short seven metre trough");
        var dip = Plan(96, x => Math.Min(5, Math.Abs(x - 48) / 6));
        Check(dip.Moving == 0 && dip.Stops == 1, "a short shallow dip does not cause a down-up reversal");
        var offsetDip = Plan(96, x => x < 48 ? Math.Min(5.5, (48 - x) / 5) : Math.Min(5, (x - 48) / 5));
        Check(offsetDip.Moving == 0, "no tiny correction remains on the lower side of a shallow dip");
        var basin = Plan(480, x => x >= 100 && x <= 380 ? 0 : 5);
        Check(basin.Moving == 2 && At(basin, 5, 240) < 21, "a wide shallow basin keeps its lower cruise height");
        var cliff = Plan(10, x => 3 * x);
        Check(cliff is { Moving: 0, Stops: 1 } && At(cliff, 0, 0) >= 49.99, "short cliff needs a stationary lift");
        var ridge = Plan(200, x => x < 100 ? 40 : 0);
        Check(ridge.Moving > 0 && ridge.Route.Points.First(p => p.AltitudeSeconds < 0).X > 100 &&
            ridge.Indices.SequenceEqual([0, ridge.Route.Points.Length - 1]) && At(ridge, 40, 200) < 23,
            "descent starts after the ridge and retains both drawn points");
        var late = Plan(500, x => x < 400 ? 0 : (x - 400) / 2);
        Check(At(late, 0, 300) < 23 && late.Stops == 1 && At(late, 0, 500) > 69.99, "late climb after flat ground");

        var dense = Line(Enumerable.Range(0, 91).Select(i => i * 8d).ToArray());
        var tightUp = FlightPlanner.Generate(dense, atlas, p => Up(p.X), 20)!;
        var tightDown = FlightPlanner.Generate(dense, atlas, p => Down(p.X), 20)!;
        Verify(tightUp, Up);
        Verify(tightDown, Down);
        Check(At(tightUp, 0, 360) is >= 65 and < 72 && At(tightDown, 90, 360) is >= 65 and < 72 &&
            tightUp.Stops is > 1 and < 35 && tightDown.Stops is > 1 and < 35,
            "overlapping radii use grouped stationary corrections instead of one flat altitude");

        var saved = JsonSerializer.Deserialize<Route>(JsonSerializer.Serialize(hills.Route, JsonFile.Options),
            JsonFile.Options)!.Checked(atlas);
        var again = FlightPlanner.Generate(saved, atlas, p => Twins(p.X), 20)!;
        Check(saved.ContentKey() == again.Route.ContentKey() &&
            again.Indices.SequenceEqual(Enumerable.Range(0, saved.Points.Length)), "regeneration is stable after reload");
        var higher = FlightPlanner.Generate(saved, atlas, p => Twins(p.X), 35)!;
        Check(higher.Route.Points.Any(p => p.AutoHold && p.HoldTarget?.AboveGround == 35) &&
            higher.Indices.Length == saved.Points.Length, "clearance can be changed on an automatic line");
        var index = Array.FindIndex(saved.Points, p => p.AutoPass);
        saved.Points[index] = saved.Points[index] with { Y = 10 };
        var bent = FlightPlanner.Generate(saved, atlas, p => Twins(p.X), 20)!;
        Check(bent.Route.Points[bent.Indices[index]].Y == 10, "a moved pass is a real turn");

        var manual = Line(0, 100, 200, 300, 400);
        var way = manual.Points;
        way[0] = way[0] with { AltitudeSeconds = .05 };
        way[1] = way[1] with { HoldMeters = 14.12345678, AltitudeSeconds = FlightSpeed.ReferenceSeconds(14.12345678) };
        way[2] = way[2] with { AltitudeMode = AltitudeMode.Smooth, HoldTarget = new(1, AboveGround: 10) };
        way[3] = way[3] with { HoldMeters = 0 };
        var kept = FlightPlanner.Generate(manual, atlas, p => 100 + p.X / 20, 35)!;
        var holds = kept.Route.Points;
        Check(holds.Length == 5 && holds[0] == way[0] && holds[1].HoldMeters == way[1].HoldMeters &&
            holds[2].AltitudeMode == AltitudeMode.Smooth && holds[3].HoldMeters == 0 && holds[4].HoldTarget?.AboveGround == 35,
            "respect short taps, explicit zero, meters and the full outgoing manual leg");
        Check(Math.Abs(At(kept, 100, 300) - 125) < 1e-6, "manual clearance refers to the next point while moving");
        var replaced = FlightPlanner.Generate(manual, atlas, p => 100 + p.X / 20, 35, false)!;
        Check(replaced.Route.Points.All(p => p.HoldMeters == null && (p.AltitudeSeconds == 0 || p.AutoHold)) &&
            way[0].AltitudeSeconds == .05 && way[1].HoldMeters == 14.12345678, "explicit overwrite leaves the source unchanged");

        var felis = new AtlasInfo("felis");
        var scaled = Line(0, 84) with { MapId = felis.Id };
        scaled.Points[1] = scaled.Points[1] with { Radius = 4.2 };
        var scaledPlan = FlightPlanner.Generate(scaled, felis, p => p.X < 42 ? 30 : 0, 20)!;
        var drop = scaledPlan.Route.Points[1];
        Check(scaledPlan.Route.Points[^1] is { X: 84, Radius: 4.2 } && drop.AltitudeMode == AltitudeMode.Smooth &&
            Math.Abs((84 - drop.X - 4.2 - drop.Radius) / felis.UnitsPerMeter -
                Math.Abs(FlightSpeed.ReferenceSeconds(-30, AltitudeMode.Smooth)) * FlightSpeed.ForwardAtReference) < 1e-6,
            "Felis budgets in scene metres and stores XY and radii in map units");
        var legacy = Line(0, 100) with { FlightReference = null };
        legacy.Points[1] = legacy.Points[1] with { Vertical = new(4, Z: 150) };
        var converted = FlightPlanner.Generate(legacy, atlas, _ => 100, 20, landingZ: 100)!;
        Check(converted.Route.FlightReference == 900 && converted.Route.Points.All(p => p.Vertical == null) &&
            legacy.Points[1].Vertical?.Z == 150, "an explicit new plan replaces legacy XYZ without mixing encodings");
        Check(FlightPlanner.Generate(Line(0, 100), atlas, p => p.X == 50 ? null : 1, 20) == null &&
            FlightPlanner.Generate(Line(0, 100), atlas, _ => double.NaN, 20) == null &&
            FlightPlanner.Generate(Line(0, 100) with { Purpose = RoutePurpose.Mixed }, atlas, _ => 1, 20) == null,
            "missing or invalid floors and mixed visits cannot produce a patrol plan");
        var high = FlightPlanner.Generate(Line(0, 100), atlas, _ => 1, 350)!;
        Check(high.Route.Checked(atlas).Points[0].AltitudeSeconds > 30 && Math.Abs(At(high, 1, 0) - 351) < 1e-6,
            "high clearance is planned and validated without clipping the climb");
        var stacked = FlightPlanner.Generate(Line(0, 0, 100), atlas, _ => 15, 20)!;
        Check(stacked.Route.Points.Length == 3 && stacked.Indices.SequenceEqual([0, 1, 2]), "retain coincident drawn vertices");

        static TerrainColumn Column(int x, int high = 140)
        {
            Layer floor = new(1000, 3, 0x11111111);
            return x is >= 80 and <= 115
                ? new([floor, new((short)(high * 10), 3, 0x22222222)], 100, high, null, false, true)
                : new([floor], 100, 100, null, false, true);
        }
        FlightPlan Crossing(Func<int, TerrainColumn> column, Route? route = null, bool over = false, double? landing = null)
        {
            TerrainColumn Sample(WorldPoint p) => column(Cell.Nearest(p).X);
            return FlightPlanner.GenerateCore(route ?? Line(0, 96, 240), atlas,
                p => LayerGrid.Surface(Sample(p).Layers) / 10d, 30, true, landing, default,
                new FlightLayers(p => p, Sample), over)!;
        }
        static TerrainColumn Island(int x) => Column(x, 250);
        static bool ReturnPath(params TerrainColumn[] columns)
        {
            var clearance = new ReturnClearance(165, 169);
            for (int i = 0; i < columns.Length; i++)
                if (!clearance.Accept(new(i, 0), columns[i])) return false;
            return true;
        }
        var lowerWater = new Layer(1086, 1, 0);
        TerrainColumn roof = new([lowerWater, new(3026, 3, 0)], 309, 309, null, false, true);
        var rim = roof with { Layers = [lowerWater] };
        var waterOnly = rim with { Ground = 108.6f, Obstacle = 109 };
        Check(ReturnPath(roof, rim, rim, roof, rim, waterOnly, Column(0)) &&
            ReturnPath(Column(0), Column(0)) && ReturnPath(Island(80), Island(81), Column(0)),
            "local return follows water beneath a verified high island and exits to open sky");
        Check(!ReturnPath(rim, waterOnly) && !ReturnPath(waterOnly, roof) &&
            !ReturnPath(roof, rim, rim, rim, rim, rim, rim) && !ReturnPath(roof, rim with { Layers = [] }) &&
            !ReturnPath(roof, rim with { Layers = [new(1300, 1, 0)] }) &&
            !ReturnPath(roof, rim with { FullRange = false }) &&
            !ReturnPath(Island(80) with { Layers = [new(1000, 3, 0), new(2500, 3, 0)] }, Island(81)),
            "no unanchored roofs, distant raster edges, missing data or disconnected lower surface on return");
        Check(!ReturnPath(roof, rim with { Wall = true }) && !ReturnPath(roof, rim with { TreeTop = 165 }) &&
            !ReturnPath(roof, rim with { Obstacle = 168 }) && !ReturnPath(roof, rim with { Ground = 169 }) &&
            !ReturnPath(roof with { Layers = [lowerWater, new(1800, 3, 0)] }) &&
            !ReturnPath(roof with { Layers = [lowerWater, new(1680, 2, 0), new(3026, 3, 0)] }),
            "a measured vertical return needs clearance throughout the correction and below the first ceiling");
        var island = Crossing(Island);
        Check(Math.Abs(island.Bands.Sum(b => b.End - b.Start) - 36) < 1e-6 && island.Bands.All(b => b.Under && b.Floor == 100) &&
            Math.Abs(At(island, 100, 90) - 130) < 1e-5 && island.Moving == 0, "follow a connected surface below an island");
        Check(Crossing(Island, over: true) is { } overPlan && !overPlan.Bands.Any(b => b.Under) &&
            At(overPlan, 100, 90) >= 280 - 1e-5, "explicit upper-surface planning");
        var bridge = Crossing(x => Column(x, 130));
        Check(bridge.Bands.All(b => !b.Under && b.Floor == 100) && At(bridge, 100, 96) is > 137.99 and < 139 &&
            bridge.Moving > 0, "short bridge at cruise height gets a bounded moving climb");
        var blocked = Crossing(x => x == 99 ? Island(x) with { Wall = true } : Island(x));
        var tree = Crossing(x => x == 90 ? Island(x) with { TreeTop = 138 } : Island(x));
        var rock = Crossing(x => x == 94 ? Island(x) with { Obstacle = 132 } : Island(x));
        var broken = Crossing(x => x == 92 ? Island(x) with { Layers = [new(1000, 3, 0), new(2500, 3, 0)] } : Island(x));
        var missing = Crossing(x => x == 93 ? Island(x) with { Layers = [new(2500, 3, 0x11111111)] } : Island(x));
        var clipped = Crossing(x => Island(x) with { FullRange = false });
        Check(new[] { blocked, tree, rock, broken, missing, clipped }.All(p => p.Bands.All(b => !b.Under) &&
            At(p, 100, 96) > 279.99), "air walls, trees, known obstacles, lost paths and incomplete columns forbid passage");
        var mid = Crossing(x => x is >= 80 and <= 115 ? Island(x) with
            { Layers = [new(1000, 3, 0x11111111), new(1300, 3, 0), new(2500, 3, 0)] } : Island(x));
        Check(mid.Bands.All(b => !b.Under && b.Heights.Length == 3) && At(mid, 100, 96) > 257.99,
            "an intermediate roof blocks the path even when the highest layer is distant");
        var water = Crossing(x => x is >= 80 and <= 115 ? Island(x) with
            { Layers = [new(1000, 1, 0), new(2500, 3, 0)] } : Island(x));
        Check(water.Bands.All(b => b.Under), "continuous shore-level water has no walking links");
        var cliffAhead = Crossing(x => x is >= 130 and <= 152 ? new([new(2500, 3, 0)], 250, 250, null, false, true) :
            Column(x, 160));
        Check(cliffAhead.Bands.All(b => !b.Under) && At(cliffAhead, 100, 96) > 189.99,
            "a climb for a later cliff invalidates a conflicting lower crossing");
        var rising = Crossing(x => x is >= 80 and <= 115 ? Island(x) with
            { Layers = [new(1100, 3, 0x11111111), new(2500, 3, 0)] } : Island(x));
        var reloaded = JsonSerializer.Deserialize<Route>(JsonSerializer.Serialize(rising.Route, JsonFile.Options),
            JsonFile.Options)!.Checked(atlas);
        Check(reloaded.Points.Any(p => p.HoldTarget?.Z is > 139.99 and < 140.01) &&
            !reloaded.Points.Any(p => p.X == 96 && p.HoldTarget?.AboveGround != null), "lower targets persist in absolute metres");
        Check(Crossing(Island, island.Route).Route.ContentKey() == island.Route.ContentKey(), "stable layer choice on regeneration");
        var launch = Line(85, 96, 240);
        Check(Crossing(Island, launch, landing: 100).Bands.All(b => b.Under) &&
            Crossing(Island, launch).Bands.All(b => !b.Under), "a stacked start requires a measured landing");
        var corner = new FlightLayers(p => new(p.X, p.X - .01),
            p => Cell.Nearest(new(p.X, p.X - .01)) == new Cell(81, 80) ? Island(81) : Island(0));
        corner.Scan(Line(0, 200).Points, atlas, 30, null, true, default);
        var hits = new List<double>();
        corner.Constrain(80, 1, (d, z) => { if (z == 250) hits.Add(d); });
        Check(hits.Count == 2 && Math.Abs(hits[0] - .5) < 1e-6 && Math.Abs(hits[1] - .51) < 1e-6,
            "both boundaries of a grazing 1 cm layered cell are considered");
        var shifted = Crossing(x => x is >= 80 and <= 115 ? Island(x) with
        {
            Layers = [new(800, 3, 0), new(1000, 3, x == 115 ? 0x11111111u : 0x22222222u), new(2500, 3, 0)]
        } : x == 79 ? Island(x) with { Layers = [new(1000, 3, 0x22222222)] } : Island(x));
        Check(shifted.Bands.All(b => b.Under && b.Floor == 100), "follow a changing local layer index, ignoring an unconnected basement");
        var reversed = Crossing(Island, Line(240, 96, 0));
        Check(reversed.Bands.All(b => b.Under) && reversed.Moving == 0, "track negative-direction cell edges");
        var pinned = Line(0, 96, 240);
        pinned.Points[0] = pinned.Points[0] with { AltitudeMode = AltitudeMode.Smooth, HoldTarget = new(1, AboveGround: 12) };
        var manualPlan = Crossing(Island, pinned);
        Check(manualPlan.Route.Points[0].HoldTarget?.AboveGround == 12 &&
            Math.Abs(Altitude.Planned(100, manualPlan.Route, 1, false) - 262) < 1e-5,
            "manual relative actions retain the ordinary surface datum including the remainder at arrival");
    }
}
