using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void FlightSpeeds()
    {
        var now = DateTimeOffset.UtcNow;
        var speed = new FlightSpeed();
        speed.Launch(0);
        Check(!speed.Observe(1000, 900, now) && !speed.Observe(1000, 900, now) &&
            speed.Estimate == null, "repeat frames cannot confirm a speed");
        speed.Observe(4000, 900, now);
        speed.Observe(7000, 1900, now);
        Check(speed.Effective(10100) == 900, "one spike cannot turn a normal mount into a butterfly");
        speed.Observe(10300, 945, now);
        speed.Observe(13300, 945, now);
        Check(speed.Effective(14000) == 945 && speed.Estimate?.Stacking == false, "measured first plateau");
        speed.Observe(21000, 990, now);
        speed.Observe(24000, 990, now);
        Check(speed.Estimate is { Stacking: true, Base: 900 } && speed.Effective(29999) == 990 &&
            speed.Effective(30000) == 1035 && speed.Effective(600000) == 1035, "continuous flight retains capped speed");
        double cross = speed.Duration(4.5, AltitudeMode.Smooth, 28000);
        Check(Math.Abs(cross - (2 + (4.22 - 1.72 * 1.1) / 1.15)) < .001, "one hold spans a layer boundary");
        speed.Observe(32000, 1035, now);
        speed.Observe(35000, 1035, now);
        var resumed = new FlightSpeed(speed.Estimate);
        Check(resumed.Effective(120000) == 1035 && speed.Effective(90000) == 1035, "no double boost on reload");
        Check(Math.Abs(resumed.Duration(0, AltitudeMode.Stop, 1, 3) - (.34 + 3 / (8.74 * 1.15))) < .0001,
            "hovering launch compensates three metres at effective speed");
        Check(Math.Abs(resumed.Duration(-2, AltitudeMode.Stop, 1) + .36 + 1.64 / 1.15) < .001,
            "descent keeps its own dead time");
        resumed.Launch(130000);
        Check(resumed.Effective(130000) == 900, "relaunch restores base");
        for (int i = 0; i < 13; i++) resumed.Observe(131000 + i * 3000, 800, now);
        Check(resumed.Effective(200000) == 800, "changed mount cannot inherit stacking");
        Check(new FlightSpeed(new(1050, null, false, now.AddDays(-8))).Estimate == null, "expire stale measurement");
    }
}
