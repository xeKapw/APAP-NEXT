using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Plugins.ShinyFarm;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void SweepMath()
    {
        WorldPoint[] ring = [new(0, 0), new(20, 0), new(20, 20), new(0, 20)];
        var area = new FarmStation(0, 20, 25, "normal", Sweep: ring, Search: "sweep", Combat: "normal", ClosedSweep: true);
        var anchor = new Waypoint(10, 10, Station: area, PointId: "a");
        var narrow = area with { Inner = [new(0, 0), new(30, 0), new(30, 30), new(15, 30), new(15, 8),
            new(12, 8), new(12, 30), new(0, 30)] };
        Check(area.CenterRadius(anchor.Position, 50) == 20 && area.CenterRadius(anchor.Position, 2) == 2 &&
            narrow.CenterRadius(anchor.Position, 20) == 2 &&
            (area with { Soft = 0, Hard = 0 }).CenterRadius(anchor.Position, 20) == 20,
            "return tolerance is bounded by the nearest station edge even inside a concavity");
        var route = new Route("id", "test", "map", "1", 1, [anchor], Purpose: RoutePurpose.Mixed, FarmVersion: 1);
        var edge = (anchor with { X = 11.9, Station = narrow, Teleport = ring[0], Actions = [new("takeoff")],
            Travel = Travel.Air, DwellSeconds = 5 }).CenterStop();
        var atlas = new AtlasInfo(Width: 100, Height: 100, MetersPerPixel: 1);
        var ground = new GroundPlanner(atlas, route);
        Check(edge is { Radius: .5, Station: not null, Teleport: null, Travel: Travel.Ground, Actions: null,
                DwellSeconds: null, Kind: WaypointKind.Stop } &&
            !ground.Reaches(edge, new(12.1, 10), null, 1) && ground.Reaches(edge, new(11.7, 10), null, 1),
            "a centre stop in a narrow corner requires a fix inside even within the minimum walking radius");
        Check(new GroundPlanner(atlas, route with { Purpose = RoutePurpose.Patrol }).Reaches(edge, new(12.1, 10), null, 1)
            && new GroundPlanner(atlas, route with { Flight = true }).Reaches(edge, new(12.1, 10), null, 1),
            "station return constraints do not change patrol or air arrivals");
        SweepCircuit? Make(FarmStation station, WorldPoint[][]? fences = null) =>
            SweepCircuit.Create(route with { Points = [anchor with { Station = station }], Fences = fences }, 0, true, true);
        foreach (var inactive in new[] { area with { Laps = 0 }, area with { Search = "rotate" },
            area with { ClosedSweep = false }, area with { Sweep = null }, area with { Sweep = [ring[1], ring[1]] } })
            Check(Make(inactive) == null, "no automatic rejoin for holds, turns, legacy or degenerate rings");
        var sites = new StationCooldowns(0, [new("b", "boss", "", "boss", anchor.X, anchor.Y, 0, false, null, [])]);
        var auto = anchor with { Station = area with { Mode = "auto" } };
        Check(!sites.Ordinary(auto) && sites.Ordinary(anchor) &&
            SweepCircuit.Create(route, 0, true, sites.Ordinary(auto)) == null &&
            SweepCircuit.Create(route with { Purpose = RoutePurpose.Patrol }, 0, true, true) == null,
            "no borrowed circuit for resolved bosses or ordinary patrol routes");
        foreach (string combat in new[] { "normal", "s" })
        {
            var station = area with { Combat = combat };
            var p = anchor with { Station = station };
            var line = route with { Points = [p] };
            var sweep = Make(station);
            Check(MixedRoute.EndsAtStation(line, 0, true) && !MixedRoute.EndsAtStation(line, 0, false) &&
                !MixedRoute.EndsAtStation(line with { Points = [p, new(1, 2)] }, 0, true) &&
                !MixedRoute.EndsAtStation(line with { Points = [p with { DwellSeconds = 2 }] }, 0, true) &&
                !MixedRoute.EndsAtStation(line with { Points = [p with { Actions = [new("takeoff")] }] }, 0, true) &&
                !MixedRoute.EndsAtStation(line with { Loop = true }, 0, true),
                "only the final station without following actions can end in place");
            Check(MixedRoute.Commands(line, 0, circuit: sweep).Select(x => x.Action.Kind).SequenceEqual(["ground", combat]) &&
                MixedRoute.Commands(line, 0, skipStation: true, circuit: sweep).Single().Action.Kind == "ground",
                "a directed circuit stays inside one action and cooling still skips the whole action");
            var departure = line with { Points = [p with { DwellSeconds = 2 }, new(100, 0, Travel: Travel.Air)] };
            var leaving = SweepCircuit.Create(departure, 0, false, true);
            var actions = MixedRoute.Commands(departure, 0, circuit: leaving).Select(c => c.Action.Kind);
            Check(actions.SequenceEqual(combat == "s" ? ["ground", "s", "wait", "takeoff"] :
                ["ground", "normal", "wait", "ground", "takeoff"]),
                "S returns once before waiting, ordinary rechecks launch after a combat-enabled dwell");
            Check(MixedRoute.Commands(departure, 0, skipStation: true, circuit: leaving)
                .Select(c => c.Action.Kind).SequenceEqual(["ground", "wait", "takeoff"]),
                "a cooling departure skips all private stops without dropping wait or launch");
            if (combat == "s")
            {
                Check(sweep == null && Make(station with { Seconds = 15 }) == null,
                    "S never creates the ordinary post-fight distance or review clock");
                foreach (int laps in new[] { 1, 2, 20 })
                {
                    var stops = MixedRoute.ShinyStops(p with { Station = station with { Laps = laps,
                        Sweep = [ring[0], .. ring, ring[0]] } }).ToArray();
                    Check(stops.Length == ring.Length * laps + 1 && !stops[^1].Scan &&
                        stops[^1].Target.Position == ring[0] && stops.All(s => s.Target.Kind == WaypointKind.Stop) &&
                        stops.Where(s => s.Scan).Select(s => s.Target.Position).SequenceEqual(Enumerable.Repeat(ring, laps).SelectMany(x => x)),
                        "one S search per vertex per lap, no duplicate closing search or extra lap");
                }
                var legacy = MixedRoute.ShinyStops(p with { Station = station with { Laps = 2, ClosedSweep = false } }).ToArray();
                Check(legacy.Length == 9 && !legacy[4].Scan && legacy[4].Target.Position == p.Position &&
                    legacy.Count(s => s.Scan) == 8, "legacy S walks back through the centre between laps without probing again");
                Check(!MixedRoute.ShinyStops(p with { Station = station with { Search = "rotate" } }).Any() &&
                    !MixedRoute.ShinyStops(p with { Station = station with { Laps = 0 } }).Any() &&
                    !MixedRoute.ShinyStops(p with { Station = null }).Any(),
                    "geometry stays dormant for rotation, zero laps and transit points");
                continue;
            }
            Check(sweep is { FinishHere: false } && !Make(station with { Seconds = 15 })!.FinishHere &&
                !MixedRoute.ShinyStops(p).Any(), "ordinary dwell requires the centre and never schedules S searches");
            sweep!.Reached();
            sweep.Reached();
            sweep.Interrupted();
            sweep.Reached();
            Check(sweep.NeedsJoin && sweep.Target == ring[2], "no progress until a new position after combat");
            sweep.Rejoin(new(8, 19));
            Check(sweep.Target == new WorldPoint(8, 20) && !sweep.Vertex,
                "join on an edge, not the old destination or another combat point");
            sweep.Reached();
            foreach (int index in new[] { 3, 0, 1, 2 })
            {
                Check(sweep.Target == ring[index] && sweep.Vertex, "directed progress across the closing edge");
                sweep.Reached();
            }
            Check(sweep.Extra && !sweep.Vertex && sweep.Target.DistanceTo(new(8, 20)) < 1e-6,
                "the closing partial edge ends at the join without crossing it twice");
            sweep.Reached();
            Check(sweep.Complete, "one full clean lap from the new entry");
            sweep.Rejoin(ring[3]);
            Check(sweep.Extra && sweep.Target == ring[3], "a fight on the final vertex requires an ordinary review");
            sweep.BeginLeg(2000);
            sweep.Reached();
            sweep.Rejoin(new(0, 9));
            sweep.Delay(1000);
            sweep.BeginLeg(25000);
            Check(!sweep.Expired(27999) && sweep.Expired(28000), "another fight cannot renew the budget and pause does not spend it");
        }
        var two = Make(area with { Laps = 2 })!;
        two.Rejoin(new(8, 7));
        Check(two.Target == new WorldPoint(11.5, 0), "far entry leads 3.5 metres along the selected edge");
        two.Reached();
        for (int i = 1; i <= 8; i++)
        {
            Check(!two.Extra && !two.Complete && two.Target == ring[i % 4], "two laps preserve all ordered vertices");
            two.Reached();
        }
        Check(!two.Complete && two.Target.DistanceTo(new(11.5, 0)) < 1e-6, "connector distance cannot shorten the last lap");
        two.Reached();
        Check(two.Complete && !two.Expired(100000), "the authored distance has no extra deadline");
        SweepCircuit Legacy(int seconds) =>
            SweepCircuit.Create(route with { FarmOrigin = "v92-farm",
                Points = [anchor with { Station = area with { Seconds = seconds } }] }, 0, true, true)!;
        var timed = Legacy(35);
        var terminal = Legacy(30);
        terminal.BeginLeg(3000);
        Check(!terminal.CanFinishAt(anchor.Position, 47999) && !terminal.CanFinishAt(null, 48000) &&
            !terminal.CanFinishAt(new(31, 10), 48000) && !terminal.CanFinishAt(new(36, 10), 48000) &&
            terminal.CanFinishAt(anchor.Position, 48000), "only a fresh inside fix can end a terminal timed visit");
        {
            var last = Legacy(65);
            for (int i = 0; i <= ring.Length; i++) last.Reached();
            Check(last.CanFinishAt(ring[0], 0), "a terminal clean lap can end in place");
            last.Interrupted();
            last.Rejoin(ring[0]);
            last.BeginLeg(1000);
            Check(!last.CanFinishAt(ring[0], 25999) && last.CanFinishAt(ring[0], 26000),
                "a fight at the last stop restarts the clean lap, a measured review expiry can end in place");
        }
        Check(timed.VisitSeconds == 45 && timed.FinishHere && Legacy(60).VisitSeconds == 60 &&
            Make(area with { Seconds = 35 })!.VisitSeconds == 0,
            "only imported ordinary rings use the 45 second visit floor instead of a second centre dwell");
        timed.BeginLeg(1000);
        timed.BeginLeg(38000);
        timed.Delay(1000);
        Check(!timed.Expired(46999) && timed.VisitElapsed(47000), "new legs never restart the v92 station clock");
        timed.Combat(42000, true);
        timed.Interrupted();
        timed.Delay(5000);
        Check(!timed.Expired(62000), "combat suspends the visit clock");
        timed.Combat(62000, false);
        Check(!timed.Expired(86999) && timed.VisitElapsed(87000), "the first late fight leaves 25 seconds to review");
        timed.Rejoin(ring[0]);
        timed.Combat(80000, true);
        timed.Interrupted();
        timed.Combat(86000, false);
        Check(!timed.Expired(92999) && timed.VisitElapsed(93000), "a second fight credits only its own duration");
        var longVisit = Legacy(90);
        longVisit.BeginLeg(0);
        longVisit.Combat(10000, true);
        longVisit.Delay(5000);
        longVisit.Combat(18000, false);
        Check(!longVisit.Expired(97999) && longVisit.VisitElapsed(98000), "a pause during battle is credited once");
        var relaunch = route with { FarmOrigin = "v92-farm", Points = [anchor with { Actions = [new("takeoff")] }] };
        var launchRing = SweepCircuit.Create(relaunch, 0, true, true)!;
        launchRing.BeginLeg(5000);
        Check(!launchRing.CanFinishAt(anchor.Position, 50000), "expiry never drops an authored takeoff");
        Check(!launchRing.FinishHere && MixedRoute.Commands(relaunch, 0, circuit: launchRing)
            .Select(c => c.Action.Kind).SequenceEqual(["ground", "normal", "takeoff"]),
            "a timed ordinary visit returns once inside the station, then launches without another walk");
        var waiting = relaunch with { Points = [relaunch.Points[0] with { DwellSeconds = 2 }] };
        Check(MixedRoute.Commands(waiting, 0, circuit: SweepCircuit.Create(waiting, 0, true, true))
            .Select(c => c.Action.Kind).SequenceEqual(["ground", "normal", "wait", "takeoff"]),
            "the separate non-combat wait between a timed ring and departure is preserved");
        var oldS = relaunch with { Points = [relaunch.Points[0] with { Station = area with { Combat = "s", ClosedSweep = false } }] };
        Check(MixedRoute.Commands(oldS, 0).Select(c => c.Action.Kind).SequenceEqual(["ground", "s", "takeoff"]) &&
            MixedRoute.ShinyStops(oldS.Points[0]).Count() == ring.Length,
            "a legacy S ring already ends with one centre arrival");
        var bend = Make(area)!;
        bend.Rejoin(new(19, -6));
        Check(bend.Target == ring[1], "lead stops at a corner");
        bend.Reached();
        Check(bend.Target == ring[2], "continue along the outgoing edge");
        var interrupted = Make(area)!;
        interrupted.Reached();
        for (int n = 0; n < 8; n++)
        {
            interrupted.Observe(new(19, 0));
            interrupted.Observe(new(10, 0));
            interrupted.Observe(new(6, 0));
            interrupted.Observe(new(10, 0));
            interrupted.Observe(new(16, 7));
            interrupted.Interrupted();
            interrupted.Observe(new(15, 0));
            interrupted.Interrupted();
            interrupted.Rejoin(ring[0]);
            interrupted.Reached();
            Check(interrupted.Extra == (n == 7) && !interrupted.Complete,
                "a long edge retains one measured advance across repeated encounters, excluding jumps and chases");
        }
        interrupted.BeginLeg(5000);
        Check(interrupted.Expired(30000), "repeated mid-edge interruptions cannot defer the allowance indefinitely");
        var crossing = Make(area with { Sweep = [ring[0], ring[2], ring[3], ring[1]] })!;
        for (int i = 0; i < 3; i++) crossing.Reached();
        crossing.Rejoin(new(10, 10));
        crossing.Reached();
        Check(crossing.Target == ring[1], "equal crossing projections retain the interrupted branch");
        var blocked = Make(area, [[new(2, 1), new(14, 1), new(14, 2), new(2, 2)]])!;
        blocked.Rejoin(new(8, 3));
        Check(blocked.Target.X == 0, "a narrow forbidden strip blocks the closest projection");
        blocked.Interrupted();
        blocked.Rejoin(new(32, 10));
        Check(blocked.NeedsJoin, "a soft-boundary return cannot certify re-entry");
        blocked.Rejoin(new(11, 10));
        Check(!blocked.NeedsJoin && blocked.Target == new WorldPoint(20, 13.5) && !blocked.Vertex,
            "after soft return the fresh centre fix selects a safe edge, not the old far-side target");
        var surrounded = Make(area, [
            [new(7, 7), new(13, 7), new(13, 8), new(7, 8)], [new(7, 12), new(13, 12), new(13, 13), new(7, 13)],
            [new(7, 7), new(8, 7), new(8, 13), new(7, 13)], [new(12, 7), new(13, 7), new(13, 13), new(12, 13)]])!;
        surrounded.Reached();
        surrounded.Interrupted();
        surrounded.Rejoin(anchor.Position);
        Check(!surrounded.NeedsJoin && surrounded.Target == ring[1] && !surrounded.Extra,
            "no open shortcut retains the mandatory vertex and grants no distance");
        surrounded.Reached();
        for (int i = 0; i < 3; i++) surrounded.Reached();
        Check(!surrounded.Complete && surrounded.Target == ring[1], "a blocked rejoin cannot shorten a clean lap");
        WorldPoint[] easy = [ring[0], new(10, 0), new(20, 4), ring[2], ring[3]];
        {
            var gradual = Make(area with { Sweep = easy })!;
            Check(gradual.Destination().Kind == WaypointKind.Stop, "first entry must reach the ring");
            gradual.Reached();
            Check(gradual.Destination().Kind == WaypointKind.Pass, "ordinary may pass a shallow bend");
            gradual.Reached();
            Check(gradual.Destination().Kind == WaypointKind.Stop, "brake for the steep bend");
            for (int i = 0; i < 3; i++) gradual.Reached();
            Check(gradual.Target == ring[0] && gradual.Destination().Kind == WaypointKind.Stop,
                "the last vertex never carries motion out of the station");
        }
        var cut = Make(area with { Sweep = easy }, [[new(9, 1), new(11, 1), new(11, 3), new(9, 3)]])!;
        cut.Reached();
        Check(cut.Destination().Kind == WaypointKind.Stop, "no rolling shortcut across an exclusion at a shallow bend");
        Check(Make(area with { Sweep = [new(0, 0), new(.0000005, 0), new(0, 0)] }) == null,
            "sub-micrometre copies cannot create an endless walk");
        var collapsed = area with { Combat = "s", Sweep = [ring[1], ring[1]], Laps = 8 };
        Check(!collapsed.HasCircuit() && !collapsed.Circuit(anchor.Position).Any() &&
            MixedRoute.Commands(route with { Points = [anchor with { Station = collapsed }] }, 0)
                .Select(c => c.Action.Kind).SequenceEqual(["ground", "s"]),
            "degenerate closed paths fall back to one stationary search instead of repeated scans");
        var duplicates = Make(area with { Sweep = [ring[0], ring[0], ring[1], ring[0]] })!;
        duplicates.Reached();
        Check(duplicates.Target == ring[1], "duplicate vertices do not consume extra searches");
        duplicates.Reached();
        duplicates.Reached();
        Check(duplicates.Complete, "a two-point out-and-back finishes once");
    }
}
