using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void RouteLiftStarts()
    {
        var date = DateTimeOffset.UtcNow;
        var mount = new FlightSpeed(new(800, 800, false, date));
        foreach (int sign in new[] { 1, -1 })
        {
            double distance = sign * 1.56 * 8 / Math.Sqrt(2);
            var leg = new FlightDisplacement(distance, AltitudeMode.Smooth, 1500);
            var sync = leg.AtForwardStart(mount, 0, 0);
            var early = leg.AtForwardStart(mount, 280, 280);
            Check(sync.Duration == 1288 && sync.StartMeters == sign * 1.2 && sync.Meters == distance &&
                early.Duration == 1468 && Math.Abs(early.StartMeters - sign * .18) < .001,
                "SW17/18/22: preserve the goal and shorten simultaneous starts in either direction");
            Check(sync.AtForwardStart(mount, 0, 0) == sync && leg.AtForwardStart(mount, 0, -1) == leg &&
                leg.AtForwardStart(mount, 1000, 1000) == leg && leg.AtForwardStart(mount, 2000, 2000) == leg,
                "renewal, unknown lead and steady flight cannot add startup distance");
            var still = new FlightDisplacement(sign * 12, AltitudeMode.Stop, 1500);
            Check(still.AtForwardStart(mount, 0, 0) == still && still.StartAt(300) == 0,
                "stationary and final-point commands keep their original clock");

            foreach (bool relative in new[] { false, true })
            {
                var height = new FlightHeight(mount);
                height.Launch(100, 0);
                var lift = new VerticalMotion();
                double offset = sign > 0 ? .28 : .19;
                var plan = lift.StartRoute(mount, 0, sign * (offset + (1.5 - offset) * 8 / 9),
                    AltitudeMode.Smooth, residual: relative ? distance : null, tracker: height);
                Check(Math.Abs(plan.Meters - distance) < .001 && lift.Pulse(30, 0) == 0 &&
                    lift.BeginForward(mount, 1000, 0) is { Duration: 1288 } &&
                    lift.BeginForward(mount, 1000, 0) == null, "price once at first forward lease after turning");
                Check(lift.Pulse(1000, 300) == 300 && lift.Pulse(1200, 300) == 300 &&
                    lift.StopPulse(1450) && lift.BeginForward(mount, 4000, 0) == null,
                    "a resumed partial hold cannot repeat the startup correction");
                double used = sign * (.45 * 1.06 * 8 / Math.Sqrt(2) + .45 * 1.2);
                Check(Math.Abs(height.ExecutedMeters - used) < .001 &&
                    Math.Abs(lift.RemainingMeters - (distance - used)) < .001 &&
                    Math.Abs(sync.PlannedRemaining(450) - lift.RemainingMeters) < .005,
                    "interrupted moving holds leave only unflown distance for the stationary tail");
                for (int t = 4000; t < 5400 && lift.Pending; t += 100) lift.Pulse(t, 180);
                Check(!lift.Pending && Math.Abs(lift.CountedSeconds - sign * 1.288) < .001 &&
                    Math.Abs(height.Read(5400).Z!.Value - 100 - distance) < .005 &&
                    Math.Abs(height.ExecutedMeters - distance) < .005 && sync.PlannedRemaining(sync.Duration) == 0,
                    "altimeter and schedule agree after multiple renewals and a long pause");
            }

            var final = new VerticalMotion();
            final.StartRoute(mount, 0, 0, AltitudeMode.Smooth, residual: sign * 2, final: true);
            Check(final.BeginForward(mount, 0, 0) == null && final.Pulse(0) == 250 &&
                final.Pulse(250) == 0 && final.Settling(1049) && !final.Settling(1050),
                "final holds keep the independent 800 ms settle before forward travel");

            foreach (int panel in new[] { 400, 800, 900, 1035 })
            {
                var speed = new FlightSpeed(new(panel, panel, false, date));
                foreach (int ms in new[] { 1, 40, 350, 999, 1500, 3000 })
                {
                    double meters = speed.VerticalDelta(0, 0, ms, sign > 0 ? VerticalDirection.Up : VerticalDirection.Down,
                        AltitudeMode.Smooth);
                    var test = new FlightDisplacement(meters, AltitudeMode.Smooth, ms).AtForwardStart(speed, 0, 0);
                    double integrated = speed.VerticalDelta(0, 0, test.Duration,
                        sign > 0 ? VerticalDirection.Up : VerticalDirection.Down, test.Mode) + test.StartAt(test.Duration);
                    Check(test.Duration > 0 && test.Duration <= ms && Math.Abs(test.StartMeters) <= 1.2 &&
                        Math.Abs(integrated - meters) < .006 && Math.Sign(integrated) == sign,
                        "short holds keep their sign and bounded startup budget at different speeds");
                }
            }

            foreach (int panel in new[] { 800, 900, 1035 })
            {
                var chest = new FlightSpeed(new(panel, panel, false, date));
                double rate = sign > 0 ? 8.74 : 8.72;
                double dead = sign > 0 ? .34 : .36;
                double expected = sign * (panel == 800 ? rate / 8 : dead + 900d / panel);
                double? seconds = VerticalMotion.StationaryHold(chest, 0, sign * (1 + dead), 0, false, false);
                var isolated = new VerticalMotion();
                isolated.Start(seconds!.Value);
                Check(Math.Abs(seconds.Value - expected) < 1e-9 && isolated.BeginForward(chest, 0, 0) == null &&
                    isolated.Pulse(0) == 300, "daily chest stationary commands retain their independent calibration");
            }
        }
    }
}
