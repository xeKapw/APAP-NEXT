using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void PinSurfaces()
    {
        var sprout = PinSurface.For("sprout-valley");
        var felis = PinSurface.For("felis");
        KiboSite reference = new("tp:1000016", "tp", "", "", 0, 0, 0, true, 104.773, [], new(1, 2), 105.5);
        Check(sprout.Ceiling == 226.935 && PinSurface.For("sprout-valley", [reference]).Ceiling == 227.5 &&
            PinSurface.For("sprout-valley", [reference with { LandingAltitude = null }]) == sprout &&
            double.IsPositiveInfinity(PinSurface.For("felis", [reference]).Ceiling),
            "only Sprout caps markers relative to the teleport landing, independent of the pin");
        Layer water = new(1013, 1, 0), middle = new(2269, 3, 0), upper = new(2270, 4, 0), island = new(3490, 3, 0);
        TerrainColumn stack = new([water, middle, upper, island], 349, 350, null, false, true);
        Check(sprout.At(stack) == middle && felis.At(stack) == island && stack.FlightTop == 350,
            "choose highest surface within the map cap without lowering flight obstacles");
        Check(sprout.At(stack with { Layers = [upper, island] }) == null &&
            sprout.At(stack with { Layers = [water, island] }) == water,
            "no invented surface at the cap and no walking links required on water");
        Check(felis.At(stack with { Layers = [new(980, 3, 0), water], Ground = 101.3f, Obstacle = null }) == water &&
            felis.At(stack with { Layers = [water, middle], Ground = 101.3f, Obstacle = null }) == middle,
            "select water above the bed or a platform above the water");
        Check(sprout.At(stack with { Wall = true }) == null &&
            sprout.At(stack with { Layers = [water, new(2010, 0, 0), island] }) == null &&
            sprout.At(stack with { Layers = [water], Obstacle = 150 }) == null &&
            sprout.At(stack with { Layers = [water], TreeTop = 124 }) == null,
            "unverified objects below the cap block a reference instead of exposing a lower surface");
        Check(Altitude.Resolve(447.6, 0, 176, 1, 241.3) == null &&
            Altitude.Resolve(101.3, 0, 30, 1, 101.3) == 131.3,
            "an overhead flag cannot turn a lower passage into a positive climb");
        var lake = new TerrainColumn([new(890, 3, 0), water], 101.3f, 102, null, false, true);
        Check(lake.LaunchLayer() == water && (lake with { Layers = [water] }).LaunchLayer() == water &&
            (lake with { Layers = [water, island] }).LaunchLayer() == null &&
            (lake with { Obstacle = 302 }).LaunchLayer() == null &&
            (lake with { TreeTop = 112 }).LaunchLayer() == null && (lake with { Wall = true }).LaunchLayer() == null,
            "water can launch over a submerged bed, never through a roof or other obstruction");
        var speed = new FlightSpeed();
        Check(Altitude.Hold(speed, 1.5, 0) == 0 && Altitude.Hold(speed, .9, 0, fine: true) == 0 &&
            Altitude.Hold(speed, 1.5, 0, fine: true) > 0 && Altitude.Hold(speed, -1.5, 0, fine: true) < 0,
            "allow small measured corrections after water takeoff while ignoring sub-metre jitter");
    }

    private static void FlightHeights()
    {
        var relativeFix = new SpatialFix("map", 1234, new(10, 4), null, null, true, true,
            PanelSpeed: 900, GroundZ: 106.6, VerticalSpeed: -3, DeltaZ: -1, AltitudeMode: "timed");
        var reading = HeightObservation.FromFix(relativeFix, 884) with { TargetZ = 145, CaptureId = 2 };
        Check(reading is { Model: "timed", DeltaZ: -1, VerticalSpeed: -3, EffectivePanel: 884,
            Agl: null, Remaining: null, Z: null }, "relative lift is not an absolute height or raw panel speed");
        Check((reading with { Z = 150, GroundZ = 100, MeasuredZ = 152 }) is { Agl: 50, Remaining: -5 },
            "calibration sample and target do not override the estimated altitude");
        Check(reading.Current(2, 2234, 1233) && !reading.Current(2, 2235, 1233) && !reading.Current(3, 1235, 1233)
            && !reading.Current(2, 1235, 1234) && !reading.Current(2, 1200, 1000), "reject stale or unrelated height");
        var calibrated = reading with { Z = 140, MeasuredZ = 138, MeasuredMs = 1100 };
        Check(calibrated.At(2, 2100, 1000)?.MeasuredZ == 138 && calibrated.At(2, 2101, 1000) is { Z: 140, MeasuredZ: null },
            "an expired calibration does not erase the current estimate");
        Check(calibrated.At(2, 1300, 1100)?.MeasuredZ == null && calibrated.At(3, 1300, 1000) == null,
            "recovery and capture changes invalidate previous measurements");
        var adopted = calibrated with { MeasuredMs = 2300 };
        Check(adopted.At(2, 3300, 1000) is { MeasuredZ: 138, Z: null, DeltaZ: null, TargetZ: null }
            && adopted.At(2, 3301, 1000) == null, "adoption starts its own clock without reviving a stale estimate");
        var goal = new HeightObservation("chest", 1200, 130, 150, GroundZ: 110, CaptureId: 7, KeepTarget: true);
        Check(goal.At(7, 6000, 1000) is { TargetZ: 150, Z: null, GroundZ: null, Agl: null, Remaining: null }
            && goal.At(7, 6000, 1200) == null && goal.At(8, 6000, 1000) == null,
            "an unchanged goal survives a long leg but not a resume or a capture change");
        var hold = goal with { Z = null, GroundZ = null, DeltaZ = 12, ActionStartZ = 130, ActionEndZ = 142, ActionMs = 1800 };
        Check(hold.At(7, 2999, 1000) is { Z: null, ActionEndZ: 142, DeltaZ: 12 }
            && hold.At(7, 3000, 1000) is { Z: null, ActionEndZ: null, DeltaZ: null, TargetZ: 150 }
            && (hold with { ActionMs = 300 }).At(7, 1500, 1000) is { ActionMs: 0, Z: null },
            "neither short nor long planned holds become current height at completion");
        foreach (int direction in new[] { -1, 1 })
        {
            var departure = new Waypoint(0, 0, Travel: Travel.Air, AltitudeSeconds: direction * 4.3,
                AltitudeMode: AltitudeMode.Smooth);
            Check(VerticalMotion.SmallTimedTail(departure, direction, direction * 1.2) &&
                !VerticalMotion.SmallTimedTail(departure, direction, direction * 1.201), "inclusive timed tail limit");
            Check(!VerticalMotion.SmallTimedTail(departure, 0, direction * .5) &&
                !VerticalMotion.SmallTimedTail(departure with { HoldMeters = 1 }, direction, direction * .5) &&
                !VerticalMotion.SmallTimedTail(departure with { HoldTarget = new(.01, Z: 120) }, direction, direction * .5),
                "never discard an unstarted lift, explicit distance or target");
        }
        var valleySpeed = new FlightSpeed(new(884, null, false, DateTimeOffset.UtcNow));
        var valleyHeight = new FlightHeight(valleySpeed);
        valleyHeight.Restore(106.6, 0);
        var valleyLift = new VerticalMotion();
        valleyLift.StartRoute(valleySpeed, 0, 4.3, AltitudeMode.Smooth, tracker: valleyHeight);
        for (int at = 0; at < 4206; at += 300) valleyLift.Pulse(at, 300);
        valleyLift.StopPulse(4206);
        double valleyTail = valleyLift.RemainingMeters;
        valleyLift.Cancel();
        Check(Math.Abs(valleyTail - (4.373 - 4.206) * 8.84 / Math.Sqrt(2)) < .00001 && VerticalMotion.SmallTimedTail(
            new(0, 0, AltitudeSeconds: 4.3, AltitudeMode: AltitudeMode.Smooth), valleyHeight.ExecutedMeters, valleyTail) &&
            Math.Abs(valleyHeight.Read(5600).Z!.Value - (106.6 + 4.266 * 8.84 / Math.Sqrt(2))) < .00001 && !valleyLift.Settling(4600),
            "valley 007: skip small tail without claiming unflown height or waiting for a stationary pulse");
        PinSurfaces();
        RouteLiftStarts();
        var speed = new FlightSpeed();
        Check(Altitude.Resolve(153.3, .4, 39, .5, 153.3) == 192.3, "measured flag altitude");
        Check(Altitude.Resolve(198, 0, 12, 1, 165) == null, "reject both possible sides of a raised flag");
        Check(Altitude.Resolve(100, 20, 20, 1, 100) == null, "reject unstable horizontal range");
        Check(Altitude.Consensus([39]) == null && Altitude.Consensus([39, 39, 80]) == 39 &&
            Altitude.Consensus([39, 39, 80, 80]) == null, "require unique multi-frame consensus");
        Check(Altitude.TakeoffHeight == 5.7 && Altitude.HoverCompensation == 6.3, "shared launch calibration");
        var model = new FlightHeight(speed);
        var air = FlightHeight.Begin(model, 100, true);
        var ground = FlightHeight.Begin(null, 100, false);
        Check(model.Read(0).Z == air.Start && ground.Start == 105.7 && ground.Lift == 0 &&
            air.Start is double start && Math.Abs(start - 99.4) < 1e-9 && air.Lift == 6.3 &&
            Math.Abs(FlightHeight.DepartureGoal(null, start, air.Lift, 100) - 105.7) < 1e-9 &&
            FlightHeight.DepartureGoal(130, start, air.Lift, 100) == 130,
            "airborne TP matches a ground launch without raising an explicit target");
        Check(FlightHeight.Begin(model, null, true).Start == null && !model.Calibrated,
            "missing ground clears stale launch predictions");
        var clearance = new Waypoint(1, 2) { HoldTarget = new(1, AboveGround: 12) };
        var exact = clearance with { AltitudeMode = AltitudeMode.Smooth, HoldTarget = new(1, Z: 112) };
        Check(Altitude.ReferenceIndex(clearance, 2) == 2 && Altitude.ReferenceIndex(exact, 2) == 3 &&
            Altitude.Adjustment(clearance, 100, 100) == 12 && Altitude.Adjustment(exact, 120, null) == -8 &&
            Altitude.Adjustment(clearance, 111, 100) == 0 && Altitude.Adjustment(exact, 112.5, null) == 0,
            "stationary and outgoing height references use signed differences outside tolerance");
        Check(Altitude.Adjustment(exact, null, 0) == null && Altitude.Adjustment(clearance, 100, null) == null &&
            Altitude.Adjustment(new(0, 0) { HoldMeters = -5 }, null, null) == -5,
            "unknown altitude falls back to the file, relative meters do not need terrain");
        var relativePoint = new Waypoint(10, 20, Vertical: new(2, AboveGround: 12));
        Check(relativePoint.Vertical!.Absolute(null) == null && relativePoint.Vertical!.Absolute(-20) == -8,
            "resolve clearance at the waypoint, never assume sea level for missing terrain");
        Check(speed.DurationForDistance(279, AltitudeMode.Stop, 0) is > 30 &&
            speed.DurationForDistance(-258, AltitudeMode.Stop, 0) is < 0, "preserve full PR44 duration above 30 seconds");
        Check(VerticalMotion.MovingLimit(100, 120, 98, 1) == 120 &&
            VerticalMotion.MovingLimit(120, 100, 98, 1) == 104, "climb above ridge before moving; finish descent after arrival");
        Check(VerticalMotion.MovingLimit(120, 100, null, 1) == null &&
            VerticalMotion.MovingLimit(100, 120, 114, 1) == null && VerticalMotion.MovingLimit(100, 101, 50, 1) == null,
            "missing terrain, ridge or negligible change cannot start moving input");
        foreach (int sign in new[] { -1, 1 })
        {
            var budget = new FlightDisplacement(sign * 12, AltitudeMode.Smooth, 2000);

            Check(budget.PlannedRemaining(0) == sign * 12 && budget.PlannedRemaining(3000) == 0 &&
                Math.Abs(budget.PlannedRemaining(1000) - sign * 12 / 2.06) < 1e-9,
                "partial moving budget counts the bonus once in the commanded direction");
        }
        foreach (double delta in new[] { 16.89, -18.88 })
        {
            double seconds = speed.DurationForDistance(delta, AltitudeMode.Smooth, 0)!.Value;
            double actual = speed.VerticalDelta(0, 0, (long)Math.Round(Math.Abs(seconds) * 1000),
                delta > 0 ? VerticalDirection.Up : VerticalDirection.Down, AltitudeMode.Smooth);
            Check(Math.Abs(actual - delta) < .01, "smooth duration and precise integration agree in both directions");
        }
        var motion = new VerticalMotion();
        motion.Start(-.3);
        motion.Pulse(1000);
        motion.Interrupt(1020);
        Check(motion.Pulse(8000) == 280 && !motion.Ascending, "resume charges only the elapsed descent before pause");
        motion.Cancel();
        Check(motion.Settling(8280) && motion.Settling(9079) && !motion.Settling(9080),
            "resumed descent delays forward travel until 800 ms after release");
        var descent = new VerticalMotion();
        descent.Start(-.5);
        Check(descent.Pulse(1000) == 300 && descent.Pulse(1300) == 200 && descent.Pulse(1500) == 0 &&
            descent.Settling(2299) && !descent.Settling(2300),
            "stationary descent settles after the last pulse");
        motion.Start(.5);
        Check(motion.Pulse(9000) == 300 && motion.Pulse(9300) == 200 && motion.Pulse(9500) == 0 &&
            motion.Settling(9500) && motion.Settling(10299) && !motion.Settling(10300),
            "settle only after the last ascent pulse, measured from scheduled release");
        var fixedMount = new FlightSpeed(new(800, 800, false, DateTimeOffset.UtcNow));
        foreach (var mode in new[] { AltitudeMode.Stop, AltitudeMode.Smooth })
        foreach (int direction in new[] { -1, 1 })
        foreach (int parts in new[] { 1, 2, 4, 8 })
        {
            double total = 0;
            for (int i = 0; i < parts; i++)
            {
                var lift = new VerticalMotion();
                double meters = direction * (mode == AltitudeMode.Stop ? 128 : (16 + .06 * parts) * 8 / Math.Sqrt(2)) / parts;
                var action = lift.StartRoute(fixedMount, 0, 0, mode, residual: meters);
                Check(Math.Abs(action.Hold - direction * 16d / parts) < 1e-8,
                    "fixed-speed displacement does not reapply reference startup loss");
                int end = 16000 / parts;
                for (int ms = 0; ms < end; ms += 100) lift.Pulse(ms);
                Check(lift.Pulse(end) == 0 && !lift.Pending, "vertical hold completes within the segment");
                total += FlightSpeed.ReferenceMeters(lift.CountedSeconds, mode) * 8 / 9;
            }
            Check(Math.Abs(total - direction * (mode == AltitudeMode.Stop ? 128 : (16 + .06 * parts) * 8 / Math.Sqrt(2))) < 1e-8,
                "fixed-speed rise and descent give the same displacement across segment splits");
        }
        Check(fixedMount.FitsHold(240, AltitudeMode.Stop, 0) &&
            fixedMount.FitsHold(-240.01, AltitudeMode.Stop, 0) &&
            speed.FitsHold(FlightSpeed.ReferenceMeters(-30, AltitudeMode.Smooth), AltitudeMode.Smooth, 0) &&
            speed.FitsHold(FlightSpeed.ReferenceMeters(30.1, AltitudeMode.Smooth), AltitudeMode.Smooth, 0),
            "measured and reference holds cross 30 seconds");
        var lastLift = new VerticalMotion().StartRoute(fixedMount, 0, 0, AltitudeMode.Smooth,
            residual: -8, final: true);
        Check(lastLift is { Mode: AltitudeMode.Stop, Hold: -1, Meters: -8 },
            "a final explicit displacement brakes even when the input is already meters");
        foreach (int panel in new[] { 754, 800, 900, 1050 })
        foreach (int sign in new[] { -1, 1 })
        {
            var mount = new FlightSpeed(new(panel, panel, false, DateTimeOffset.UtcNow));
            var final = new VerticalMotion().StartRoute(mount, 0, sign * 2, AltitudeMode.Smooth, final: true);
            double expected = FlightSpeed.ReferenceMeters(sign * 2, AltitudeMode.Smooth);
            Check(final.Mode == AltitudeMode.Stop && Math.Abs(final.Meters - expected) < .01 &&
                final.Hold == mount.ForMeters(expected, AltitudeMode.Stop, 0),
                "terminal moving command brakes without changing its signed displacement");
            var moving = new VerticalMotion();
            var action = moving.StartRoute(mount, 0, sign * 2, AltitudeMode.Smooth);
            Check(action.Hold == mount.Duration(sign * 2, AltitudeMode.Smooth, 0) &&
                action.Mode == AltitudeMode.Smooth && Math.Sign(action.Meters) == sign,
                "shared moving hold uses the signed route duration and the current panel");
            Check(moving.Pulse(0, 0) == 0 && moving.Pulse(1000, 140) == 140 &&
                moving.Pulse(2000, 500) == 300 && moving.StopPulse(2100) &&
                moving.CountedSeconds == sign * .24 && moving.BlocksParty(7000),
                "only the forward lease and pre-interruption time count, never the pause");
            Check(moving.Pulse(7100, 300) == 300 && moving.StopPulse(7350) &&
                Math.Abs(moving.CountedSeconds - sign * .49) < 1e-9, "resume a partial moving command");
            double left = moving.RemainingMeters;
            moving.Cancel();
            var tail = moving.StartRoute(mount, 7400, 0, AltitudeMode.Stop, residual: left);
            Check(Math.Abs(left) < Math.Abs(action.Meters) && Math.Sign(left) == sign &&
                tail.Hold == mount.ForMeters(left, AltitudeMode.Stop, 7400),
                "a short leg converts just the remaining height to a stationary hold");
        }
        var telemetry = new VerticalMotion();
        var shared = new FlightHeight(fixedMount);
        shared.Restore(null, 6);
        telemetry.StartRoute(fixedMount, 100, 0, AltitudeMode.Stop, residual: -8, tracker: shared);
        telemetry.Pulse(100, 200);
        var partial = shared.Preview(200, "timed");
        Check(partial.Z == null && Math.Abs(partial.DeltaZ!.Value - 5.2) < 1e-9 && Math.Abs(partial.VerticalSpeed!.Value + 8) < 1e-9 &&
            partial.Mode == "timed" && shared.Preview(900, "timed").VerticalSpeed == 0 &&
            telemetry.CountedSeconds == 0 && telemetry.StopPulse(250) && telemetry.CountedSeconds == -.15,
            "observing a partial descent does not consume the lease or invent a datum");
        shared.Correct(124.8);
        telemetry.Pulse(1000, 200);
        telemetry.StopPulse(2000);
        Check(shared.Origin == 120 && Math.Abs(shared.Z!.Value - 123.2) < 1e-9 && Math.Abs(telemetry.RemainingMeters + 5.2) < 1e-9,
            "a late frame cannot extend the descent across a pause or past expiry");
        shared.Correct(125);
        Check(shared.Origin == 120 && shared.Z == 125 && shared.Read(2200).DeltaZ == 5, "rejoin corrects drift without moving launch ground");
        Check(shared.TimedReading(2300, true, true).Z == 125 && shared.TimedReading(3500, true, false) == default &&
            shared.TimedReading(3600, false, true) is { Z: null, DeltaZ: 0 } && shared.Z == 125,
            "a restart during rejoin invalidates published altitude, not the controller checkpoint");
        shared.Hold(3700, 250, VerticalDirection.Up, AltitudeMode.Stop);
        shared.Release(3950);
        Check(shared.TimedReading(4000, false, true) is { Z: null, DeltaZ: 2 } &&
            shared.TimedReading(3900, true, true) == default && shared.TimedReading(4100, false, true).DeltaZ == 0,
            "each interrupted stream reports only its own rise, including a backwards clock");
        shared.Correct(130);
        Check(shared.TimedReading(4200, false, true).Z == 130, "measured correction restores absolute publication");
        var changing = new FlightSpeed(new(800, 800, false, DateTimeOffset.UtcNow));
        var live = new FlightHeight(changing);
        live.Launch(100, 0);
        var correction = new VerticalMotion();
        correction.StartDistance(VerticalMotion.Plan(changing, 0, 8, .1, 0, false)!.Value);
        for (int at = 0; at < 1000; at += 250)
        {
            live.Advance(at);
            if (at == 500) for (int i = 0; i < 3; i++) changing.Food(.8);
            correction.TrackHold(live, at, correction.Pulse(at));
        }
        live.Release(1000);
        Check(Math.Abs(live.Z!.Value - 107.2) < 1e-9, "fixed 800 XYZ reacts to mid-hold food without repricing prior leases");
        foreach (int sign in new[] { -1, 1 })
        {
            var routeHeight = new FlightHeight(speed);
            routeHeight.Restore(100, FlightHeight.GroundRise - FlightHeight.HoverLift);
            var leg = new VerticalMotion();
            leg.StartRoute(speed, 0, 0, AltitudeMode.Stop, extra: FlightHeight.HoverLift, tracker: routeHeight);
            for (int t = 0; leg.Pending; t += 200) leg.Pulse(t);
            Check(Math.Abs(routeHeight.Z!.Value - 105.7) < .005, "hover compensation restores the launch rise exactly once");
            double afterLaunch = routeHeight.Z!.Value;
            var cruise = leg.StartRoute(speed, 2000, sign * 3, AltitudeMode.Smooth, tracker: routeHeight);
            leg.Pulse(2000, 300);
            leg.Pulse(2200, 300);
            leg.StopPulse(2450);
            double rest = leg.RemainingMeters;
            Check(Math.Abs(routeHeight.Z!.Value + rest - afterLaunch - cruise.Meters) < .005,
                "partial forward lease and remaining lift share one signed budget");
            leg.Cancel();
            leg.StartRoute(speed, 3000, 0, AltitudeMode.Stop, residual: rest, tracker: routeHeight);
            for (int t = 3000; leg.Pending; t += 250) leg.Pulse(t);
            Check(Math.Abs(routeHeight.Z!.Value - afterLaunch - cruise.Meters) < .005, "braking consumes only the unflown tail");
        }
        foreach (int sign in new[] { -1, 1 })
        foreach (int panel in new[] { 800, 900 })
        {
            var motor = new FlightSpeed(new(panel, panel, false, DateTimeOffset.UtcNow));
            var estimate = new FlightHeight(motor);
            estimate.Restore(100, 0);
            var timed = new VerticalMotion();
            var command = timed.StartRoute(motor, 0, sign * 3, AltitudeMode.Stop, tracker: estimate);
            timed.Pulse(0);
            timed.Pulse(300);
            timed.Advance(500);
            for (int i = 0; i < 3; i++) motor.Food(.8);
            timed.Pulse(600);
            timed.Pulse(900);
            timed.StopPulse(1000);
            double flown = sign * panel / 100d * (.5 + .5 * .8);
            Check(Math.Abs(estimate.Z!.Value - 100 - flown) < 1e-8 &&
                Math.Abs(timed.RemainingMeters + flown - command.Meters) < 1e-8,
                "timed leases split a speed change inside a pulse and retain the actual residual");
            double tail = timed.RemainingMeters;
            timed.Cancel();
            timed.StartRoute(motor, 4000, 0, AltitudeMode.Stop, residual: tail, tracker: estimate);
            for (int t = 4000; timed.Pending; t += 200) timed.Pulse(t);
            Check(Math.Abs(estimate.Z!.Value - 100 - command.Meters) < .005,
                "rejoin consumes the residual at the new speed without charging the pause");
        }
        var paused = new VerticalMotion();
        paused.Start(-1);
        paused.Pulse(100, 220);
        Check(paused.StopPulse(190) && !paused.StopPulse(5000) && paused.CountedSeconds == -.09 &&
            paused.Pulse(6000, 100) == 100 && paused.CountedSeconds == -.09,
            "pause charges only to key release, repeated observation cannot debit twice");
        var diagonal = new VerticalMotion();
        diagonal.Start(.15);
        Check(diagonal.Pulse(500, 150) == 150 && diagonal.Pulse(650, 100) == 0 &&
            !diagonal.Settling(650) && diagonal.BlocksParty(1049) && !diagonal.BlocksParty(1050),
            "a completed moving hold keeps forward input available and guards party switching");
        var takeoff = new VerticalMotion().StartRoute(fixedMount, 0, 4.6878, AltitudeMode.Stop);
        var hover = new VerticalMotion().StartRoute(fixedMount, 0, 4.6878, AltitudeMode.Stop, extra: air.Lift);
        Check(Math.Abs(fixedMount.Duration(0, AltitudeMode.Stop, 0, air.Lift) - .7875) < 1e-9 &&
            Math.Abs(hover.Hold - takeoff.Hold - .7875) < 1e-9 &&
            Math.Abs(hover.Meters - takeoff.Meters - air.Lift) < .01,
            "fixed 800 hover correction matches standalone and appended holds");
        foreach (var (mode, rate) in new[] { (AltitudeMode.Stop, 8d), (AltitudeMode.Smooth, 1.06 * 8 / Math.Sqrt(2)) })
        {
            Check(fixedMount.DurationForDistance(-rate, mode, 0) is double seconds && Math.Abs(seconds + 1) < 1e-12 &&
                Math.Abs(fixedMount.VerticalDelta(0, 0, 1000, VerticalDirection.Down, mode) + rate) < .00001 &&
                Math.Abs(fixedMount.VerticalDelta(0, 0, 100, VerticalDirection.Up, mode) - rate / 10) < .00001,
                "fixed 800 integrates the entire hold and inverts signed displacement");
        }
        Check(fixedMount.DurationForDistance(30.06 * 8 / Math.Sqrt(2), AltitudeMode.Smooth, 0) is > 29.999999 &&
            fixedMount.DurationForDistance(30.06 * 8 / Math.Sqrt(2) + .01, AltitudeMode.Smooth, 0) is > 30,
            "fixed calibration keeps the excess beyond 30 seconds");
        Check(new FlightDisplacement(5.9, AltitudeMode.Smooth, 1000).PlannedRemaining(500) == 2.95, "measured partial flight budget");
        double maxFlagError = 0;
        foreach (var (ms, segments, observed) in new[] { (16004,1,91), (16037,2,92), (16050,4,93),
            (16055,8,94), (16014,1,91), (16073,8,94), (12014,1,69), (12150,12,72) })
        {
            double predicted = 0;
            for (int i = 0; i < segments; i++)
                predicted += fixedMount.VerticalDelta(0, 0, ms / segments + (i < ms % segments ? 1 : 0),
                    VerticalDirection.Up, AltitudeMode.Smooth);
            Check(Math.Abs(predicted - (ms / 1000d + .06 * segments) * 8 / Math.Sqrt(2)) < 1e-9, "fixed 800 matches timed flight across split holds");
            maxFlagError = Math.Max(maxFlagError, Math.Abs(predicted - observed));
        }
        Check(maxFlagError < 1, "SW4, SW5 and SW7 stay within one metre of all eight measured flags");
        var limited = VerticalMotion.Adjustment(fixedMount, 0, 8, 500);
        var sprint = VerticalMotion.Adjustment(fixedMount, 0, 8, 500, sprinting: true);
        Check(limited == (500, 4d) && sprint.Milliseconds == 500 &&
            Math.Abs(sprint.Meters - .16 * 8.74 * 800 / 900) < 1e-9,
            "limited chest corrections charge startup only when fixed calibration is unavailable");
        fixedMount.Food(.8);
        fixedMount.Food(.8);
        fixedMount.Food(.8);
        Check(Math.Abs(fixedMount.VerticalDelta(0, 0, 1000, VerticalDirection.Up, AltitudeMode.Stop) - 6.4) < 1e-9, "food excludes fixed calibration at launch");
        Check(VerticalMotion.Plan(speed, 0, -12, 1, 0, true)?.Seconds == 0 &&
            VerticalMotion.Plan(speed, 0, -12, 1, 0, false)?.Seconds < 0, "defer descent until inside the measured circle");
        Check(VerticalMotion.Plan(speed, 0, 2, 2, 3, false)?.Seconds == 0 &&
            VerticalMotion.Plan(speed, 0, 3, 2, 3, false) == null, "accept tolerance after the final correction, never schedule a fourth");
        motion.Start(2);
        motion.Pulse(1000);
        motion.Cancel();
        Check(!motion.Pending && motion.Pulse(1100) == 0 && motion.BlocksParty(1100),
            "early height stop cancels renewal but keeps the party switch guard");
        foreach (int sign in new[] { -1, 1 })
        {
            Check(VerticalMotion.Plan(speed, 0, sign * 260, .1, 0, false) is { } plan &&
                Math.Abs(FlightSpeed.ReferenceMeters(plan.Seconds, AltitudeMode.Stop) - sign * 260) < 1e-9,
                "long XYZ corrections use the full signed curve");
            var longMotion = new VerticalMotion();
            var lift = longMotion.StartRoute(speed, 0, sign * 45, AltitudeMode.Stop);
            Check(Enumerable.Range(0, 100).All(i => longMotion.Pulse(i * 300) == 300), "bounded long hold lease");
            longMotion.Interrupt(30500);
            Check(Math.Abs(longMotion.RemainingMeters - (lift.Meters - FlightSpeed.ReferenceMeters(sign * 30, AltitudeMode.Stop))) < 1e-8 && longMotion.Pulse(40000) == 300,
                "interruption excludes the gap after the last lease");
            for (int t = 40300; t < 55000; t += 300) longMotion.Pulse(t);
            Check(longMotion.Pulse(55000) == 0 && !longMotion.Pending && longMotion.RemainingMeters == 0,
                "resumed hold spends exactly the remaining 15 seconds");
        }
        Check(!speed.FitsHold(double.MaxValue, AltitudeMode.Stop, 0) &&
            !fixedMount.FitsHold(double.NaN, AltitudeMode.Smooth, 0), "reject overflowing or invalid holds");
        var height = new FlightHeight(new FlightSpeed());
        height.Launch(100, FlightHeight.GroundRise);
        height.Hold(0, 1000, VerticalDirection.Up, AltitudeMode.Stop);
        Check(height.Read(0).Z == 105.7, "ground launch includes the initial rise");
        height.Reset();
        Check(height.Read(400) is { Mode: "fast", Z: null, VerticalSpeed: 0 },
            "short blind recovery cannot resume the previous climb or its absolute height");
        height.Hold(450, 300, VerticalDirection.Down, AltitudeMode.Stop);
        Check(height.Read(600) is { Mode: "fast", Z: null }, "timed descent after XY recovery stays uncalibrated");
        FlightHeight.Begin(height, 200, true);
        Check(height.Read(1500) is { Z: double z, DeltaZ: 0, Mode: "precise", VerticalSpeed: 0 } &&
            Math.Abs(z - 199.4) < 1e-9,
            "air teleport alone restores precision and supersedes any pending movement before compensation");
        height.Launch(100, null);
        Check(height.Read(0) is { Z: null, Mode: "fast" }, "unknown launch rise is not zero");
        height.Launch(null, 5);
        Check(!height.Calibrated, "missing floor cannot anchor a flight");
        height.Launch(100, 5);
        Check(height.Read(1000) is { Z: 105, DeltaZ: 5, Mode: "precise" }, "launch offset counted once");
        height.Hold(1000, 300, VerticalDirection.Up, AltitudeMode.Stop);
        Check(Math.Abs(height.Read(1050).Z!.Value - 105.45) < 1e-8 && Math.Abs(height.Read(1100).VerticalSpeed!.Value - 9) < 1e-8, "short holds have no dead time");
        Check(height.Read(1099) == default, "older frames cannot publish future displacement");
        height.Hold(1200, 300, VerticalDirection.Up, AltitudeMode.Stop);
        var first = height.Read(1500);
        Check(Math.Abs(first.Z!.Value - (105 + .5 * 9)) < 1e-8 && height.Read(10000) == first,
            "overlapping renewals count only once; no drift after expiry");
        height.Hold(10000, 300, VerticalDirection.Down, AltitudeMode.Stop);
        height.Release(10130);
        Check(Math.Abs(height.Read(10500).Z!.Value - (105 + .37 * 9)) < 1e-8, "early release clips descent");
        height.Hold(10600, 300, VerticalDirection.Down, AltitudeMode.Stop);
        height.Reset();
        Check(height.Read(11000) is { Z: null, Mode: "fast", DeltaZ: 0 }, "interruption discards anchor and lease");
        height.Hold(12000, 300, VerticalDirection.Up, AltitudeMode.Smooth);
        var relative = height.Read(13000);
        Check(relative.Z == null && Math.Abs(relative.DeltaZ!.Value - .318 * 9 / Math.Sqrt(2)) < 1e-8,
            "a new relative interval cannot restore the absolute reference");
        height.Launch(-20, 0);
        Check(height.Read(14000) is { Z: -20, Mode: "precise" }, "fresh calibration replaces prior displacement");
    }
}
