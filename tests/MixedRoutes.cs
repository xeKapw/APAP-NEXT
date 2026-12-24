using System.Text.Json;
using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Plugins.ShinyFarm;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void MixedRoutes()
    {
        var atlas = new AtlasInfo("felis", "3", 800, 600, .25);
        CheckRouteBoundary(atlas);
        var walk = new Route("walk", "walk", atlas.Id, atlas.Version, 1, [new(8, 9), new(9, 10, Station: new(30, 0, 0))]);
        Check(RoutePurpose.Accepts(walk, "farm_shiny") && RoutePurpose.Accepts(walk, "patrol") &&
            MixedRoute.Upgrade(walk).Checked(atlas).Points[1].Station?.Combat == "normal" &&
            !RoutePurpose.Accepts(walk with { Points = [new(8, 9)] }, "farm_shiny"),
            "ground stations are available to batches without changing patrol ownership");
        Check(RouteMovement.Steps(walk, 1) is [{ Kind: "ground" }], "patrol ignores legacy station commands");
        var transfer = walk with { Points = [new(8, 9, WaypointKind.Takeoff, AltitudeSeconds: 2, AltitudeMode: AltitudeMode.Smooth),
            new(10, 11, Travel: Travel.Air), new(12, 13)] };
        Check(RouteMovement.Steps(transfer, 0) is [{ Kind: "takeoff" }, { Kind: "ascend", Mode: AltitudeMode.Smooth }] &&
            RouteMovement.Steps(transfer, 1) is [{ Kind: "air" }, { Kind: "dismount", Automatic: true }] &&
            RouteMovement.Steps(transfer, 2) is [{ Kind: "ground" }], "movement plan handles air to ground without a visit");
        ConversionMap Map(string id) => new(atlas, [], [new(102, 70)]);
        ConvertedLine Read(string json) => RouteConversion.Read(json, "felis", Map, mixed: true).Single();
        string Json<T>(T data) => JsonSerializer.Serialize(data, JsonFile.Options);
        Route Open(string json)
        {
            var line = Read(json);
            Check(line is { Route: not null, Error: null, Approach: null, Farm: true }, "single editable draft " + line.Error);
            return line.Route!;
        }
        Check(Read(Json(walk with { Points = [new(8, 9), new(9, 10)] })).Error == "route.purpose",
            "a patrol without a station cannot become a farm draft");
        Check(Read("""
            {"id":"old","name":"patrol","mapId":"felis","mapVersion":"3","routePlugin":"patrol",
             "points":[{"x":8,"y":20},{"x":10,"y":20}]}
            """).Error == "route.purpose", "an explicitly identified patrol cannot enter the old farm importer");
        Check(Read("""{"name":"walk","map_id":"felis","waypoints":[{"x":8,"y":20},{"x":10,"y":20}]}""")
            is { Farm: false, Route.Purpose: RoutePurpose.Patrol }, "legacy patrol stays patrol in a mixed import batch");
        var mixed = Open("""
            {"name":"mix","id":"ref","map_id":"felis","actions_version":1,
              "farm_profile":{"step_interval_ms":140,"use_q":false,"hard_fences":[{"points":[[200,200],[220,200],[220,250]]}]},
              "waypoints":[
                {"id":"tp","x":8,"y":20,"departure_ref":{"kind":"teleport","x":8,"y":20}},
                {"id":"a","x":60,"y":0,"ground_arrival":true,"farm_seconds":30,"patrol_loop":[[40,0],[60,20],[64,0]]},
                {"id":"launch","x":80,"y":0,"ground_arrival":true,"altitude_seconds":2.14,
                  "actions":[{"kind":"takeoff"},{"kind":"ascend","seconds":2.14,"mode":"stop"}]},
                {"id":"b","x":120,"y":0,"ground_arrival":false,"farm_fence_radius_m":22,
                  "patrol_loop_repeats":0,"patrol_loop":[[130,0],[138,10],[133,12]],
                  "actions":[{"kind":"descend","seconds":1.2,"mode":"smooth"},{"kind":"dismount"}]},
                {"waypoint_id":"end","x":150,"y":0,"ground_arrival":true,"realtime_astar":false}]}
            """);
        Check(mixed is { FarmVersion: 1, FarmOrigin: "v92-farm", FarmOptions.Delay: 140, PreviewOnly: true,
            Points.Length: 5, Fences.Length: 1 } && mixed.Points[0].Teleport == new WorldPoint(102, 70),
            "preserve authored interval, map transform, single departure and fence");
        Check(mixed.Points[2].Actions is [{ Kind: "takeoff" }, { Kind: "ascend", Seconds: 2.14, Mode: AltitudeMode.Stop }] &&
            mixed.Points[3].Station is { Laps: 0, ClosedSweep: true, Sweep.Length: 3, Seconds: 0, Soft: 22 },
            "timing is represented once and radius-only camp keeps explicit zero laps");
        Check(mixed.PreviewReason() == "route.mixedHeight" &&
            new GroundPlanner(atlas, mixed).Plan(mixed).HeightIssue == 3 &&
            new[] { "patrol", "farm", "farm_shiny" }.All(plugin => !RoutePurpose.Accepts(mixed, plugin)),
            "draft cannot run through existing plugins");
        var saved = Json(mixed);
        Check(mixed.Points[^1].PointId == "end" && mixed.Points[^1].V92Options?["realtime_astar"]?.GetValue<bool>() == false
            && mixed.V92Profile?["use_q"]?.GetValue<bool>() == false && mixed.V92Profile["hard_fences"] == null,
            "retain explicit false overrides and source point ids without duplicating fence geometry");
        Route Site(string search, string combat)
        {
            var points = mixed.Points.ToArray();
            points[3] = points[3] with { Station = points[3].Station! with { Search = search, Combat = combat } };
            return Open(Json(mixed with { Points = points }));
        }
        foreach (var search in new[] { "sweep", "rotate" })
        foreach (var combat in new[] { "normal", "s" })
        {
            var changed = Site(search, combat);
            var plan = new GroundPlanner(atlas, changed).Plan(changed);
            var steps = plan.Steps!;
            Check(plan.Legs.Select(l => l.Travel).SequenceEqual([Travel.Ground, Travel.Ground, Travel.Air, Travel.Ground])
                && steps.SelectMany(xs => xs).Count(a => a.Kind == "teleport") == 1
                && steps[2] is [{ Kind: "ground" }, { Kind: "takeoff" }, { Kind: "ascend", Seconds: 2.14 }]
                && steps[3].Select(a => a.Kind).SequenceEqual(["air", "descend", "dismount", search == "sweep" ? "hold" : search, combat])
                && steps[1] is [{ Kind: "ground" }, { Kind: "sweep" }, { Kind: "normal" }]
                && steps[4] is [{ Kind: "ground" }], "ordered arrival, dismount, combat and ground departure");
            var restored = changed.Points.ToArray();
            restored[3] = restored[3] with { Station = restored[3].Station! with { Search = "sweep", Combat = "normal" } };
            Check(Json(changed with { Points = restored }) == saved, "switching B changes nothing else");
        }
        var direct = mixed with { Points = [mixed.Points[0], mixed.Points[1], mixed.Points[3] with { Actions = null },
            mixed.Points[4]] };
        Check(MixedRoute.Steps(direct, 1) is [.., { Kind: "normal" }, { Kind: "takeoff", Automatic: true }] &&
            MixedRoute.Steps(direct, 2) is [{ Kind: "air" }, { Kind: "dismount", Automatic: true }, _, _],
            "directly launch after combat, dismount before the next camp");
        var lastAir = direct.Points[2] with { Actions = null, Station = null };
        var endAir = direct with { Points = [direct.Points[1], lastAir] };
        Check(MixedRoute.AutomaticTransfer(direct, 2) && MixedRoute.AutomaticTransfer(endAir, 1) &&
            !MixedRoute.AutomaticTransfer(direct with { SpatialVersion = 1 }, 2) &&
            !MixedRoute.AutomaticTransfer(endAir with { Points = [direct.Points[1], lastAir, lastAir] }, 1),
            "automatic clearance is limited to a direct takeoff into a landing or final air destination");
        Check(!MixedRoute.AutomaticTransfer(mixed, 3) &&
            !MixedRoute.AutomaticTransfer(transfer with { Purpose = RoutePurpose.Mixed }, 1) &&
            !MixedRoute.AutomaticTransfer(endAir with { Points = [direct.Points[1],
                lastAir with { Actions = [new("descend", 1, AltitudeMode.Stop), new("land")] }] }, 1),
            "manual departure and arrival lifts retain control of the entire transfer");
        var five = Site("rotate", "s");
        five.Points[3] = five.Points[3] with { Actions = [new("dismount")] };
        five = five.Checked(atlas);
        static (FarmAction Action, Waypoint Target)[] RunPlan(Route route) =>
            [.. Enumerable.Range(0, route.Points.Length).SelectMany(i => MixedRoute.Commands(route, i))];
        var commands = RunPlan(five);
        var low = five with { Points = [.. five.Points], FarmOptions = five.FarmOptions! with
            { PatrolLanding = true, RequireWorld = true, PauseOnFind = true, ShinyAxis = true, MinimapScore = .73 } };
        low.Points[2] = low.Points[2] with { Actions = [new("takeoff")] };
        Check(MixedRoute.SingleLandingScan(five, 0, false) && MixedRoute.SingleLandingScan(five, 0, true) &&
            MixedRoute.SingleLandingScan(five, 3, false) && !MixedRoute.SingleLandingScan(five, 3, true) &&
            MixedRoute.SingleLandingScan(low, 3, true), "TP and transit do not use the full S party cycle");
        Check(RunPlan(low).Where(c => c.Action.GuardWalk(c.Target)).Select(c => c.Action.Kind)
            .SequenceEqual(["ground", "ground", "s", "ground"]),
            "guard the walk to launch and the S return, excluding TP, ordinary combat, takeoff and flight");
        var reopened = Open(Json(low)).Checked(atlas);
        Check(!Json(five).Contains("minimapScore") && reopened.FarmOptions?.MinimapScore == .73,
            "the optional map score survives editing and is omitted on older lines");
        Check(new[] { -0.01, 1.01 }.All(score =>
            Read(Json(low with { FarmOptions = low.FarmOptions! with { MinimapScore = score } })).Error == "route.minimapScore"),
            "invalid map thresholds report the specific setting");
        Check(reopened.FarmOptions is { PatrolLanding: true, RequireWorld: true, PauseOnFind: true, ShinyAxis: true } &&
            RunPlan(reopened).Select(c => c.Action.Kind).SequenceEqual(
                ["ground", "ground", "normal", "ground", "takeoff", "air", "s", "ground"]) &&
            RunPlan(reopened).All(c => c.Target.AltitudeSeconds == 0),
            "low flight and opt-in S settings survive editing without a hold or a transit battle");
        Check(MixedRoute.NormalBattle(five) is { Smart: false, Axis: ["E", "R", "attack", "attack", "attack"], Delay: 140, Rounds: 1, Cooldown: 0 } &&
            MixedRoute.NormalBattle(five with { FarmOptions = new(false, ["E", "attack"], 240, 0, 7) })
                is { Smart: false, Axis: ["E", "attack"], Delay: 240, Rounds: 1 },
            "normal battle keeps the authored sequence while rounds belong to the batch");
        Check(five.PreviewOnly && five.PreviewReason() == null && RoutePurpose.Accepts(five, "farm_shiny") &&
            !RoutePurpose.Accepts(five, "patrol") && !RoutePurpose.Accepts(five, "farm"),
            "mixed wire flag blocks old clients, batch alone accepts the supported line");
        Check(commands.Select(c => c.Action.Kind).SequenceEqual(
            ["ground", "ground", "normal", "ground", "takeoff", "ascend", "air", "s", "ground"]) &&
            commands.Count(c => c.Target.Teleport != null) == 1 && commands[0].Target.Teleport == five.Points[0].Teleport &&
            commands[0].Target.Radius == 24 && five.Points[0].Radius == 4 &&
            commands[4].Target.Kind == WaypointKind.Takeoff && commands[5].Target.AltitudeSeconds == 2.14 &&
            commands[5].Target.Position == five.Points[2].Position && commands[6].Target.AltitudeSeconds == 0,
            "one TP, ordinary A, launch on the ground, timed lift once at source, S owns dismount, walk out");
        var a = five.Points[1];
        var b = five.Points[3];
        foreach (int sign in new[] { 1, -1 })
        {
            FarmAction Meters(double delta, AltitudeMode mode) =>
                RouteMovement.Lift(Math.Round(FlightSpeed.ReferenceSeconds(delta, mode), 8), mode) with { HoldMeters = Math.Abs(delta) };
            var moving = Meters(sign * (1.06 * 8 / Math.Sqrt(2)), AltitudeMode.Smooth);
            var stop = Meters(-sign * 8, AltitudeMode.Stop);
            var stored = Open(Json(five with { Points = [five.Points[0], a with { Actions = [moving] },
                b with { Actions = [stop, new("dismount")] }] }));
            var leg = MixedRoute.Commands(stored, 2).ToArray();
            Check(stored.PreviewReason() == null && leg[0].Target.HoldMeters == sign * (1.06 * 8 / Math.Sqrt(2)) &&
                leg[1].Target.HoldMeters == -sign * 8 && leg[2].Target.HoldMeters == null &&
                MixedRoute.Commands(stored, 1).All(c => c.Target.HoldMeters == null),
                "meter commands follow the departing air leg and the stationary stop exactly once");
            var panel = new FlightSpeed(new(800, 800, false, DateTimeOffset.UtcNow));
            foreach (var (_, target) in leg.Take(2))
            {
                var hold = new VerticalMotion().StartRoute(panel, 1, target.AltitudeSeconds, target.AltitudeMode,
                    residual: target.HoldMeters);
                Check(Math.Abs(Math.Abs(hold.Hold) - 1) < 1e-9 && hold.Meters == target.HoldMeters,
                    "explicit farm displacement uses the same fixed panel calibration as patrol");
            }
            foreach (var invalid in new[] { moving with { HoldMeters = -5.9 }, moving with { Seconds = 7 },
                moving with { HoldMeters = 0 }, moving with { Kind = "dismount", Mode = null, Seconds = null } })
                Check(Read(Json(stored with { Points = [a with { Actions = [invalid] }] })).Error != null,
                    "mixed actions reject inconsistent units and meters on non-flight commands");
        }
        foreach (double seconds in new[] { 1.25, -2.75 })
        {
            var lift = RouteMovement.Lift(seconds, AltitudeMode.Smooth);
            var line = Open(Json(five with { Points = [five.Points[0], a with { Actions = [lift] },
                b with { Actions = [new("descend", .5, AltitudeMode.Stop), new("dismount")] }, five.Points[4]] }));
            var preview = new GroundPlanner(atlas, line).Plan(line);
            Check(line.PreviewReason() == null && preview.HeightIssue == null &&
                preview.Steps![1] is [.., { Kind: "normal" }, { Kind: "takeoff" }, { Mode: AltitudeMode.Smooth }] &&
                RoutePurpose.Accepts(line, "farm_shiny") && !RoutePurpose.Accepts(line, "patrol"),
                "a departing hold follows takeoff after a visit and stays in farm only");
            foreach (var skip in new[] { false, true })
            {
                var departureSteps = MixedRoute.Commands(line, 1, skipStation: skip).ToArray();
                var end = MixedRoute.Commands(line, 2, skipStation: skip).ToArray();
                Check(departureSteps[^1].Action.Kind == "takeoff" && departureSteps.All(c => c.Target.AltitudeSeconds == 0) &&
                    end[0].Action.Kind == "air" && end[0].Target.AltitudeMode == AltitudeMode.Smooth &&
                    end[0].Target.AltitudeSeconds == seconds && end[0].Target.Position == b.Position &&
                    end[1].Target is { AltitudeMode: AltitudeMode.Stop, AltitudeSeconds: -.5 } &&
                    end[2].Action.Kind == (skip ? "dismount" : "s") && line.Points[2].AltitudeSeconds == 0,
                    "one moving command per leg, then the target's stationary descent, even on cooldown");
            }
            var launch = line with { Points = [line.Points[0] with { Actions = [new("takeoff"), lift] },
                b with { Kind = WaypointKind.Pass, Station = null, Actions = [lift] }, line.Points[2]] };
            Check(launch.PreviewReason() == null && RunPlan(launch).Where(c => c.Action.Kind == "air")
                .Select(c => c.Target.AltitudeSeconds).SequenceEqual([seconds, seconds]) &&
                RunPlan(launch).Count(c => c.Action.Kind is "s" or "normal") == 1,
                "TP departure and consecutive air legs each own one signed hold and no transit combat");
            foreach (var blocked in new[] {
                line with { Points = [line.Points[1], five.Points[4]] },
                line with { Points = [line.Points[1]] },
                line with { Points = [line.Points[1] with { Actions = [lift, lift] }, line.Points[2]] },
                line with { Points = [line.Points[1] with { Actions = [lift, new("land")] }, line.Points[2]] } })
                Check(blocked.PreviewReason() == "route.mixedHeight" &&
                    new GroundPlanner(atlas, blocked).Plan(blocked).HeightIssue == 0,
                    "ground, terminal, conflicting or pre-landing moving actions identify the source point");
        }
        var parked = a.Station! with { Combat = "s", Search = "rotate", Soft = 1, Laps = 1 };
        Route WithRing(FarmStation site) => five with { Points = [a with { Station = site }] };
        var restoredRing = Open(Json(WithRing(parked))).Points[0];
        Check(restoredRing.Station!.Sweep!.SequenceEqual(parked.Sweep!) && !MixedRoute.ShinyStops(restoredRing).Any(),
            "shrinking a stationary search does not delete or walk a parked circuit");
        Check(Read(Json(WithRing(parked with { Search = "sweep", Laps = 0 }))).Error == null &&
            Read(Json(WithRing(parked with { Search = "sweep" }))).Error == "farm.sweepOutside" &&
            Read(Json(WithRing(parked with { Combat = "normal", Search = "sweep" }))).Error == "farm.sweepOutside" &&
            Read(Json(WithRing(parked with { Sweep = [new(-1, 0), a.Position] }))).Error == "farm.badZone",
            "active circuits obey current boundaries and parked paths still obey map bounds");
        var entry = new KiboSite("b1", "boss", "", "first", a.X, a.Y, 1, true, null, []);
        var timers = new StationCooldowns(0, [entry]);
        var normal = a with { Station = a.Station! with { Mode = "normal" } };
        var same = normal with { X = a.X + .04, Y = a.Y - .04, PointId = "other",
            Station = normal.Station! with { Combat = "s", Search = "rotate" } };
        var other = five with { Id = "other", Points = [same] };
        var named = same with { Station = same.Station! with { Mode = "boss" } };
        var bossLine = other with { Points = [named] };
        Check(bossLine.PreviewReason() == null && RoutePurpose.Accepts(bossLine, "farm_shiny") &&
            timers.ShinyBoss(named) == entry && timers.ShinyBoss(a) == null && timers.ShinyBoss(same) == null &&
            timers.ShinyBoss(same with { Station = same.Station! with { Mode = "auto" } }) == null &&
            timers.ShinyBoss(named with { X = a.X + 100 }) == null,
            "only explicitly selected S bosses bind to the catalogue, with no implicit camping");
        Check(MixedRoute.Commands(bossLine, 0).Select(c => c.Action.Kind).SequenceEqual(["ground", "s"]) &&
            !MixedRoute.ShinyStops(named).Any() &&
            MixedRoute.Commands(bossLine, 0, skipStation: true).Single().Action.Kind == "ground" &&
            timers.Start(bossLine, named, 1, 0, 0) == 0,
            "one S boss search without a respawn wait, normal mob timer or hidden patrol");
        var flyOver = five with { Points = [five.Points[0], named with { Travel = Travel.Air, DwellSeconds = 2,
            Actions = [new("descend", 1.5, AltitudeMode.Stop), new("land"), new("takeoff"), new("ascend", 3, AltitudeMode.Stop)] }, b] };
        Check(flyOver.PreviewReason() == null && MixedRoute.Commands(flyOver, 1, skipStation: true).Select(c => c.Action.Kind)
            .SequenceEqual(["air", "descend", "land", "wait", "takeoff", "ascend"]),
            "daily limit skips only S combat and keeps a landing, explicit pause and relaunch");
        var neighbours = new StationCooldowns(0, [entry, entry with { Id = "b2", X = a.X + 8 }]);
        Check(neighbours.AtBoss(named, entry, named.Position) &&
            !neighbours.AtBoss(named, entry, new(a.X + 6, a.Y)) &&
            FarmStation.BossSubject(five.MapId, entry.Id) == "farm/felis/b1" &&
            named.Station!.DailyFull(5) && !named.Station.DailyFull(4) &&
            !(named.Station with { BossDailyLimit = 0 }).DailyFull(500),
            "boss identity follows the measured nearest site and uses the shared daily subject");
        Check(timers.Start(five, normal, 1, 1000, 5000) == 601000 &&
            timers.Start(other, same, 1, 16000, 18000) == 0 &&
            timers.SkipMs(other, same, 1, 20000, false) == 581000,
            "ordinary and S share a ten-minute interval by map, layer and rounded centre; a second kill never extends it");
        Check(!timers.HasReady(other, 20000) && timers.SkipMs(other, same, 2, 20000, false) == 0 &&
            timers.HasReady(five with { Points = [normal, b] }, 20000) &&
            timers.SkipMs(other, same, 2, 20000, true) == 581000 &&
            timers.SkipMs(other, same, 1, 601000, true) == 0 && timers.HasReady(other, 601000),
            "all cooled in an earlier round allows search, ready neighbours enable skips, expiry on arrival wins");
        Check(timers.SkipMs(other with { MapId = "elsewhere" }, same, 1, 5000, true) == 0 &&
            timers.SkipMs(other, same with { Layer = same.Layer + 1 }, 1, 5000, true) == 0 &&
            timers.SkipMs(other, same with { X = a.X + .06 }, 1, 5000, true) == 0 &&
            timers.SkipMs(other, same with { Station = null }, 1, 5000, true) == 0,
            "overlapping areas, other layers, other maps and intermediate points do not inherit a timer");
        foreach (var mode in new[] { "auto", "boss" })
        {
            var boss = normal with { Station = normal.Station! with { Mode = mode } };
            Check(timers.Start(five, boss, 2, 610000, 620000) == 0 &&
                timers.SkipMs(five, boss, 1, 5000, true) == 0,
                "forced boss and catalogue-resolved stations do not use mob timers");
        }
        var custom = new StationCooldowns(45, []);
        Check(custom.FirstInWindow(null, 1000) == 1000 && custom.FirstInWindow(1000, 45999) == 1000 &&
            custom.FirstInWindow(1000, 46000) == 46000,
            "a long patrol keeps the first low bar until a full respawn period has elapsed");
        Check(custom.Start(other, same, 1, 500, 51000) == 0 &&
            custom.Start(other, same, 1, 51000, 54000) == 96000 &&
            custom.SkipMs(five, normal, 1, 55000, true) == 41000 &&
            custom.Start(five, normal, 2, 96000, 101000) == 141000 &&
            custom.SkipMs(five with { Purpose = RoutePurpose.FarmShiny }, normal, 2, 102000, true) == 0,
            "custom window uses the observed time, expires and starts again without affecting native S");
        var start = five.Points[0] with { X = 118, Kind = WaypointKind.Pass, Actions = [new("takeoff"), new("takeoff")] };
        var exact = five with { Points = [start, b] };
        var departure = MixedRoute.Commands(exact, 0).ToArray();
        Check(departure.Length == 2 && departure[0].Target is { Radius: 4, X: 118, Kind: WaypointKind.Stop } &&
            departure[1].Target is { Kind: WaypointKind.Takeoff, Teleport: null, Radius: 4, X: 118 } &&
            departure[0].Target.Teleport == five.Points[0].Teleport, "separate arrival and icon, stop on an action, launch once");
        Check(!five.CombatStop(five.Points[2]) && five.CombatStop(b) && five.CombatStop(a) &&
            !five.CombatStop(five.Points[4]), "task overlay uses actual stations, not every stop");
        Check(Json(five) == Json(Open(Json(five))), "reloading a runnable mixed route does not bake derived commands");
        var centre = a.Position;
        var ring = a.Station!.Sweep!;
        Check((a.Station with { Laps = 2 }).Circuit(centre).SequenceEqual([.. ring, .. ring, ring[0], centre]) &&
            (a.Station with { Laps = 2, ClosedSweep = false }).Circuit(centre).SequenceEqual([.. ring, centre, .. ring, centre]) &&
            !(a.Station with { Laps = 0 }).Circuit(centre).Any() &&
            !(a.Station with { Search = "rotate" }).Circuit(centre).Any(),
            "closed, centre-return, zero-lap and disabled rings stay distinct");
        foreach (var search in new[] { "sweep", "rotate" })
        foreach (var combat in new[] { "normal", "s" })
        {
            var station = b.Station! with { Search = search, Combat = combat, Laps = 1 };
            var line = five with { Points = [five.Points[0], a, b with { Actions = null, Station = station }, five.Points[4]] };
            var launch = MixedRoute.Commands(line, 1).ToArray();
            var arrival = MixedRoute.Commands(line, 2).ToArray();
            var coolArrival = MixedRoute.Commands(line, 2, skipStation: true).ToArray();
            Check(coolArrival.Select(c => c.Action.Kind).SequenceEqual(["air", "dismount"]) &&
                coolArrival[0].Target.Position == b.Position &&
                MixedRoute.Commands(line, 1, skipStation: true).Select(c => c.Action.Kind)
                    .SequenceEqual(["ground", "takeoff"]),
                "cooling skips only station combat and its private circuit, retaining arrival, landing and launch");
            Check(line.PreviewReason() == null && launch.Select(c => c.Action.Kind)
                .SequenceEqual(["ground", "normal", "ground", "takeoff"]) &&
                launch[^2].Target.Position == a.Position && arrival[0].Action.Kind == "air" &&
                arrival.Count(c => c.Action.Kind == "dismount") == (combat == "s" ? 0 : 1) &&
                arrival.Count(c => c.Action.Kind == combat) == 1 &&
                MixedRoute.ShinyStops(line.Points[2]).Count(s => s.Scan) == (combat == "s" && search == "sweep" ? 3 : 0) &&
                arrival.All(c => c.Target.Teleport == null && c.Action.Kind != "takeoff") &&
                arrival.Last().Target.Position == b.Position,
                "independent search/combat, return to launch, one landing owner and no remount on exit");
        }
        foreach (var path in new WorldPoint[]?[] { null, [centre, centre] })
        {
            var empty = b.Station! with { Search = "sweep", Sweep = path, Laps = 1 };
            var fixedPoint = b with { Station = empty };
            var noPath = five with { Points = [a, fixedPoint] };
            Check(empty.SearchStep() == "rotate" && !MixedRoute.ShinyStops(fixedPoint).Any() &&
                MixedRoute.Steps(noPath, 1)[^2].Kind == "rotate" &&
                MixedRoute.Commands(noPath, 1).Select(c => c.Action.Kind).SequenceEqual(["air", "s"]),
                "an S draft without a usable ring still scans all directions at one stop");
            Check((empty with { Laps = 0 }).SearchStep() == "hold" &&
                (empty with { Laps = 0, Search = "rotate" }).SearchStep() == "rotate",
                "only an explicit zero-lap sweep is a stationary no-turn probe");
        }
        var down = five with { Points = [five.Points[0], a, b with { Actions =
            [new("descend", 1.25, AltitudeMode.Stop)] }, five.Points[4]] };
        Check(MixedRoute.Commands(down, 2).Select(c => c.Action.Kind).SequenceEqual(["air", "descend", "s"]) &&
            RunPlan(down).Single(c => c.Action.Kind == "descend").Target.AltitudeSeconds == -1.25,
            "implicit landing after a descent still descends before the station");
        var relay = down with { Points = [five.Points[0], a, b with { DwellSeconds = 4, Actions =
            [new("descend", 1.25, AltitudeMode.Stop), new("land"), new("takeoff"), new("ascend", 2.6, AltitudeMode.Stop)] },
            b with { PointId = "next" }] };
        var keep = MixedRoute.Commands(relay, 2, skipStation: true).ToArray();
        Check(keep.Select(c => c.Action.Kind).SequenceEqual(["air", "descend", "land", "wait", "takeoff", "ascend"]) &&
            keep[1].Target.AltitudeSeconds == -1.25 && keep[3].Action.Seconds == 4 && keep[^1].Target.AltitudeSeconds == 2.6 &&
            MixedRoute.Commands(down, 2, skipStation: true).Select(c => c.Action.Kind).SequenceEqual(["air", "descend", "dismount"]),
            "arrival descent, explicit or automatic landing, wait and departure climb survive a cooling station");
        var one = five with { Points = [a with { Actions = null }] };
        Check(one.PreviewReason() == null && RunPlan(one).All(c => c.Target.Teleport == null),
            "a manual single station needs no fake flight or teleport");
        var old = Open(Json(five).Insert(1, "\"engageOnWay\":true,"));
        Check(!Json(old).Contains("engageOnWay") && RunPlan(old).Select(c => c.Action).SequenceEqual(commands.Select(c => c.Action)),
            "stale travel-combat preference is dropped and cannot enable fights");
        var transit = Open("""
            {"name":"transit","map_id":"felis","actions_version":1,"farm_profile":{},
             "waypoints":[{"x":8,"y":20,"farm_seconds":20,"farm_fence_radius_m":12},
               {"x":16,"y":20,"must_reach":true,"actions":[{"kind":"takeoff"}]},
               {"x":24,"y":20,"ground_arrival":false,"actions":[{"kind":"dismount"}]},
               {"x":25,"y":20,"must_reach":true,"patrol_loop":[[24,20],[26,20]]},
               {"x":26,"y":20,"farm_seconds":30},{"x":27,"y":20}]}
            """);
        Check(transit.PreviewReason() == null && transit.Points.Select(transit.CombatStop)
            .SequenceEqual([false, false, false, false, true, false]) &&
            RunPlan(transit).Select(c => c.Action.Kind).SequenceEqual(
                ["ground", "ground", "takeoff", "air", "dismount", "ground", "ground", "normal", "ground"]),
            "TP, takeoff, dismount, unbound ring and final stop cannot fight even beside the station");
        var none = Open("""
            {"name":"no stations","map_id":"felis","actions_version":1,"farm_profile":{"roam_shape":"zone"},
             "waypoints":[{"x":8,"y":20},{"x":10,"y":20,"must_reach":true},{"x":12,"y":20}]}
            """);
        Check(none.PreviewReason() == "convert.noStations" && !RoutePurpose.Accepts(none, "farm_shiny") &&
            RunPlan(none).All(c => c.Action.Kind == "ground"),
            "v92's implicit last-point fallback cannot turn an ordinary endpoint into a camp");
        var cleared = five with { Points = [five.Points[0], a, b with { Station = null }, five.Points[4]] };
        Check(MixedRoute.Commands(cleared, 2).Select(c => c.Action.Kind).SequenceEqual(["air", "dismount"]) &&
            !cleared.CombatStop(cleared.Points[2]), "removing a station preserves dismount but removes combat");
        Check(new[] { five with { Loop = true },
            five with { Points = [a with { Actions = [new("mount")] }] },
            five with { Points = [a with { Actions = [new("ascend", 1, AltitudeMode.Stop)] }] },
            five with { Points = [a with { Vertical = new(3, Z: 55) }] },
            five with { Points = [five.Points[0]] } }.All(r =>
                r.PreviewReason() != null && !RoutePurpose.Accepts(r, "farm_shiny")),
            "unsupported actions cannot be smuggled in by a batch or a saved playlist");
        var retrySource = Open("""
            {"name":"retry","map_id":"felis","actions_version":1,"farm_profile":{"death_retry_count":2},
             "waypoints":[{"x":8,"y":20,"departure_ref":{"kind":"teleport","x":8,"y":20}},
                 {"x":60,"y":0,"ground_arrival":true,"farm_seconds":30}]}
            """);
        Check(retrySource.FarmOptions?.DeathRetryCount == 2 && retrySource.PreviewReason() == null,
            "v92 death retry setting maps to an executable mixed line");
        var healing = Open(Json(five with { FarmOptions = five.FarmOptions! with { DeathRetryCount = 2 } }));
        var pin = new WorldPoint(102, 70);
        Check(healing.FarmOptions?.DeathRetryCount == 2 && healing.PreviewReason() == null &&
            RoutePurpose.Accepts(healing, "farm_shiny") && healing.HealingPin(null) == pin &&
            RunPlan(healing).Select(c => c.Action).SequenceEqual(commands.Select(c => c.Action)),
            "both stations share the line retry threshold without changing initial travel");
        Check(MixedRoute.Commands(healing, 0, healedAt: pin).Single().Target is { Teleport: null, Radius: 24 }
            && MixedRoute.Commands(healing, 0).Single().Target.Teleport == pin,
            "a confirmed healing landing replaces only this attempt's first teleport");
        var landing = healing.Points[0] with { X = 114, Actions = [new("takeoff"), new("ascend", 2, AltitudeMode.Stop)] };
        var resumedLaunch = healing with { Points = [landing, five.Points[3]] };
        Check(MixedRoute.Commands(resumedLaunch, 0, healedAt: pin).ToArray() is
            [{ Target: { X: 114, Teleport: null } }, { Action.Kind: "takeoff" }, { Action.Kind: "ascend" }],
            "a separate real landing and takeoff sequence survive a healing trip");
        var bossStart = healing with { Points = [landing with { BossName = "boss" }, five.Points[3]] };
        static KiboSite Node(double x, string kind = "tp", bool enabled = true) =>
            new("id", kind, "", "node", x, 280, 0, enabled, null, []);
        KiboSite[] nodes = [Node(500, "boss"), Node(500, enabled: false), Node(408), Node(80), Node(520)];
        var nearest = bossStart.HealingPin(new(125, 70), nodes, .25);
        Check(nearest == new WorldPoint(130, 70) && bossStart.HealingPin(new(12, 70), nodes, .25) == new WorldPoint(20, 70)
            && bossStart.HealingPin(null, nodes[..3], .25) == null && bossStart.HealingPin(null) == null,
            "boss start uses nearest active ordinary map pin in metres, excluding the boss pin");
        Check(MixedRoute.Commands(bossStart, 0, healedAt: nearest).First().Target.Teleport == pin &&
            MixedRoute.Commands(bossStart, 0, healedAt: pin).First().Target.BossName == "boss" &&
            MixedRoute.Commands(healing, 0, healedAt: nearest).First().Target.Teleport == pin,
            "a distinct healing pin never bypasses the real departure or its boss check");
        Check((healing with { Points = [five.Points[1]] }).HealingPin(null, nodes, .25) == null,
            "manual start never sends the party to an unrelated teleport");
        var plain = new Route("ground", "normal", atlas.Id, atlas.Version, 5,
            [new(20, 20), new(22, 21, Station: new(20, 10, 0))]);
        Check(Open(Json(plain)).Points[1].Station is { Search: "sweep", Combat: "normal", ClosedSweep: false },
            "ordinary farm keeps center return");
        const string standalone = """
            {"id":"local","name":"isolated","mapId":"felis","mapVersion":"3","revision":2,"routePlugin":"farm",
            "points":[{"x":20,"y":10,"station":{"seconds":0,"soft":20,"hard":0,"closedSweep":true,
              "sweep":[{"x":21,"y":11},{"x":22,"y":11}],"laps":0}}]}
            """;
        var isolated = Open(standalone);
        static Route Local(string json)
        {
            using var file = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
            return RouteConversion.ReadLocal(file);
        }
        var localFarm = Local(standalone).Checked(atlas);
        Check(RoutePurpose.Accepts(localFarm, RoutePurpose.FarmShiny) &&
            !RoutePurpose.Accepts(localFarm, RoutePurpose.Patrol) &&
            RoutePurpose.Accepts(Local(Json(plain)).Checked(atlas), "farm"),
            "standalone closed rings pass the batch import gate and ground jobs keep their original purpose");
        Check(localFarm is { Id: "local", Revision: 2, Purpose: RoutePurpose.Mixed, FarmOrigin: "isolated" } &&
            localFarm.Points[0].Station is { ClosedSweep: true, Combat: "normal" } &&
            localFarm.ContentKey() == isolated.ContentKey() && Local(Json(localFarm)).ContentKey() == localFarm.ContentKey() &&
            Local(Json(plain)).Purpose == RoutePurpose.Patrol, "local load upgrades standalone farm only, preserving identity and revision");
        Check(isolated.FarmOrigin == "isolated" && isolated.Points[0].Station is { Laps: 0, ClosedSweep: true },
            "recognize isolated shape before ordinary checks");
        var shiny = new Route("s", "S", atlas.Id, atlas.Version, 2, [
            new(5, 5, WaypointKind.Takeoff, Teleport: new(5, 5)),
            new(20, 10, WaypointKind.Pass, Travel: Travel.Air, Vertical: new(2, Z: 88)),
            new(30, 10, Travel: Travel.Air, Vertical: new(3, AboveGround: 25))],
            Flight: true, Purpose: "farm_shiny", SpatialVersion: 1);
        var original = Json(shiny);
        var fromS = Open(original);
        Check(fromS is { SourceId: "s", SpatialVersion: null } && !Json(fromS).Contains("engageOnWay") &&
            fromS.Points[1] is { Station: null, Vertical.Z: 88 } &&
            fromS.Points[2] is { Station: { Search: "rotate", Combat: "s" }, Vertical.AboveGround: 25 } &&
            Json(shiny) == original, "S stops and flyovers remain distinct without modifying the source");
        Check(Read(Json(mixed with { FarmVersion = 9 })).Error == "route.mixedVersion" &&
            Read(Json(mixed with { Points = [mixed.Points[0], mixed.Points[0]] })).Error == "route.mixedId",
            "future versions and duplicate point ids cannot be flattened into another route");
    }

    private static void CheckRouteBoundary(AtlasInfo atlas)
    {
        WorldPoint[] edge = [new(5,5), new(95,5), new(95,95), new(60,95),
            new(60,35), new(40,35), new(40,95), new(5,95)];
        WorldPoint[] hole = [new(12,12), new(18,12), new(18,18), new(12,18)];
        var start = new Waypoint(20,60, Teleport: new(110,110), PointId: "tp",
            Station: new(30, 0, 0, Search: "sweep", Combat: "s"));
        var stop = new Waypoint(80,60, PointId: "farm", Station: new(30, 0, 0, Search: "sweep", Combat: "normal"));
        var source = new Route("test", "test", atlas.Id, atlas.Version, 1, [start, stop], Fences: [hole],
            Purpose: RoutePurpose.Mixed, FarmVersion: 1);
        var line = (source with { Boundary = edge }).Checked(atlas);
        var planner = new GroundPlanner(atlas, line);
        Check(!planner.Clear(start.Position, stop.Position) && !planner.Clear(new(1,1), new(2,2)) &&
            !planner.Clear(new(15,15), new(15,15)) && planner.Clear(new(20,20), new(80,20)),
            "route boundary blocks exits, concave shortcuts and separate exclusion areas");
        var path = planner.Plan(line).Legs.Single().Path;
        Check(path.Length > 2 && path.Zip(path.Skip(1)).All(pair => planner.Clear(pair.First, pair.Second)),
            "ground route detours inside the concave boundary");
        foreach (var point in line.Points)
        {
            var area = point.Station!;
            Check(area.Limit(point.Position, new(50,60), line.Fences) == StationLimit.Hard &&
                area.Limit(point.Position, new(15,15), line.Fences) == StationLimit.Hard &&
                !area.CanStep(point.Position, start.Position, stop.Position, line.Fences),
                "route limit applies to both normal and S combat and the entire proposed step");
        }
        var air = line with { Points = [start, stop with { Travel = Travel.Air }] };
        Check(planner.Plan(air).Legs.Single().Gap, "flight preview reports a boundary crossing");
        void Invalid(Route value, string key)
        {
            try { value.Checked(atlas); Check(false, key); }
            catch (DataError e) { Check(e.Key == key, "boundary validation " + key); }
        }
        Invalid(air, "route.boundaryFlight");
        Invalid(line with { Boundary = [edge[0], edge[2], edge[1], edge[^1]] }, "route.boundaryShape");
        Invalid(line with { Points = [start, stop with { X = 50 }] }, "route.boundaryPoints");
        WorldPoint[] sweep = [new(70,60), new(50,60), new(80,70)];
        var ring = stop with { Station = stop.Station! with { Sweep = sweep } };
        Invalid(line with { Points = [start, ring] }, "route.boundaryPoints");
        var disabled = ring with { Station = ring.Station! with { Search = "rotate" } };
        Check((line with { Points = [start, disabled] }).Checked(atlas).Points[1].Station!.Sweep == sweep,
            "an inactive patrol is retained");
        var encoded = JsonSerializer.Serialize(line, JsonFile.Options);
        var decoded = JsonSerializer.Deserialize<Route>(encoded, JsonFile.Options)!.Checked(atlas);
        Check(encoded.Split("\"boundary\"").Length == 2 && !encoded.Contains("routeBoundary") &&
            decoded.Boundary!.SequenceEqual(edge) && decoded.Points[1].Station!.OutsideHard(stop.Position, new(50,60)),
            "only one copy of the route boundary is shared and reloaded");
        var cleared = (decoded with { Boundary = null }).Checked(atlas);
        Check(!cleared.Points[1].Station!.OutsideHard(stop.Position, new(50,60)) &&
            !JsonSerializer.Serialize(cleared, JsonFile.Options).Contains("\"boundary\""),
            "removing the boundary clears runtime limits and preserves the legacy schema");
        var legacy = new Route("old", "old", atlas.Id, atlas.Version, 1,
            [new(20,60, Station: new(30, 0, 0, Outer: [new(10,50), new(30,50), new(30,70), new(10,70)])),
             new(80,60, Station: new(30, 0, 0))]) { Boundary = edge };
        var upgraded = MixedRoute.Upgrade(legacy.Checked(atlas));
        Check(upgraded.Points[0].Station!.OutsideHard(start.Position, stop.Position) &&
            !upgraded.Points[1].Station!.OutsideHard(stop.Position, start.Position) &&
            upgraded.Points[1].Station!.OutsideHard(stop.Position, new(50,60)),
            "legacy ground routes keep station-specific limits separate from the shared boundary");
        Invalid(line with { Boundary = [new(5,5), new(10,10), new(20,20)] }, "route.boundaryShape");
        Check(decoded.ContentKey() != cleared.ContentKey(), "sharing distinguishes routes with different limits");
    }
}
