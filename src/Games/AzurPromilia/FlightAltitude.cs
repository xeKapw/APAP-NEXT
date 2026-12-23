using Apap.Core;

namespace Apap.Games.AzurPromilia;

internal sealed record Altitude(string Status, double? Height = null, double? Low = null, double? High = null)
{
    // Ground launch establishes a datum. A hovering TP already has some clearance
    // and only needs the missing jump, never both terms in the vertical command.
    internal const double TakeoffHeight = FlightHeight.GroundRise;
    internal const double HoverCompensation = FlightHeight.HoverLift;
    // A single range is symmetric about the reference. Never infer the sign from the magnitude.
    public static Altitude Estimate(double h, double d, double r, double error, bool above)
    {
        if (!double.IsFinite(h + d + r + error) || d < 0 || r < d || error < 0) return new("invalid");
        static double Vertical(double range, double horizontal) =>
            Math.Sqrt(Math.Max(0, (range - horizontal) * (range + horizontal)));
        double rise = Vertical(r, d);
        double min = Vertical(Math.Max(0, r - .5), d + error);
        double max = Vertical(r + .5, Math.Max(0, d - error));
        if (!double.IsFinite(max)) return new("invalid");
        if (min < 5) return new("unstable");
        return new("ok", Math.Round(h + (above ? rise : -rise), 1),
            Math.Round(h + (above ? min : -max), 1), Math.Round(h + (above ? max : -min), 1));
    }

    // The ground below the player is a lower bound, never a measurement of the player's Z.
    internal static double? Resolve(double pin, double distance, double range, double error, double floor)
    {
        var below = Estimate(pin, distance, range, error, false);
        var above = Estimate(pin, distance, range, error, true);
        if (above is not { Height: { } z, Low: { } lo, High: { } hi } ||
            !double.IsFinite(floor) || below.High >= floor - 1 || lo < floor - 1 || hi - lo > 5) return null;
        return z;
    }

    internal static bool NearGround(double ground, double pin, double distance, double range, double error)
    {
        if (Math.Abs(ground - pin) > .6 || range + .5 < distance - error || error < 0) return false;
        double horizontal = Math.Max(0, distance - error);
        double upper = Math.Sqrt(Math.Max(0, (range + .5) * (range + .5) - horizontal * horizontal));
        return pin + upper <= ground + 3;
    }

    internal static double? Consensus(IReadOnlyList<int> readings)
    {
        if (readings.Count < 2) return null;
        var sorted = readings.Order().ToArray();
        int best = 0;
        double? result = null;
        for (int i = 0; i < sorted.Length; i++)
        {
            int end = i + 1;
            while (end < sorted.Length && sorted[end] - sorted[i] <= 1) end++;
            if (end - i < 2 || end - i < best) continue;
            result = end - i == best ? null : (sorted[i] + sorted[end - 1]) * .5;
            best = end - i;
        }
        return result;
    }

    // Relative actions never need a datum. A missing datum for a fixed target selects the saved hold.
    internal static double? Adjustment(Waypoint point, double? current, double? floor)
    {
        if (point.HoldMeters is double amount) return amount;
        if (point.HoldTarget is not { } target || current is not double level ||
            !double.IsFinite(level) || target.Absolute(floor) is not double goal) return null;
        double delta = goal - level;
        return Math.Abs(delta) <= target.Tolerance ? 0 : delta;
    }

    internal static int ReferenceIndex(Waypoint point, int index) =>
        point.AltitudeMode == AltitudeMode.Smooth ? index + 1 : index;

    internal static double Planned(double origin, Route route, int pending, bool finishing)
    {
        double z = origin + TakeoffHeight;
        int count = Math.Min(route.Points.Length, pending + (finishing ? 1 : 0));
        for (int i = 0; i < count; i++)
        {
            var point = route.Points[i];
            z += point.HoldMeters ?? FlightSpeed.Meters(point.AltitudeSeconds, point.AltitudeMode);
        }
        return z;
    }

    internal static double Hold(FlightSpeed speed, double delta, long now, bool sprinting = false) =>
        Math.Abs(delta) < 2.5 ? 0 : speed.ForMeters(delta, AltitudeMode.Stop, now,
            sprinting ? null : speed.MeasuredRate(AltitudeMode.Stop, now));
}
