namespace Apap.Games.AzurPromilia;

// Only moving patrol and mixed-route legs opt in at the first actual forward lease.
// Chest commands use their independent stationary conversion and never enter this path.
internal readonly record struct FlightDisplacement(double Meters, AltitudeMode Mode, int Duration,
    double StartMeters = 0)
{
    // SW17–23: extra vertical distance at 800 panel speed relative to steady forward flight.
    // Interpolate the observed command leads conservatively. Do not extrapolate past 1.2 m.
    internal FlightDisplacement AtForwardStart(FlightSpeed speed, long now, long leadMs)
    {
        if (Mode != AltitudeMode.Smooth || StartMeters != 0 || leadMs is < 0 or >= 1000 ||
            Duration <= 1 || Meters == 0) return this;
        const double simultaneous = 1.2, early = .18;
        double gain = leadMs <= 280
            ? simultaneous + (early - simultaneous) * leadMs / 280
            : early * (1000 - leadMs) / 720;
        gain *= Math.Min(1, speed.Effective(now) / 800) * Math.Min(1, Duration / 1500d);

        // Price only the startup increment at dispatch. Keep the original signed goal and
        // never lengthen a command or turn an already tiny hold into a reverse pulse.
        double nominal = speed.VerticalDelta(now, now, now + Duration, VerticalDirection.Up, Mode);
        if (gain <= 0 || gain >= nominal) return this;
        double ms = speed.ForMeters(nominal - gain, Mode, now) * 1000;
        int duration = (int)Math.Clamp(Math.Round(ms), 1, Duration);
        if (duration == Duration) return this;
        return this with { Duration = duration, StartMeters = Math.CopySign(gain, Meters) };
    }

    // Spread the signed credit over the first active second. Pauses and renewals use
    // cumulative held time, so an unfinished leg only earns its consumed fraction.
    internal double StartAt(long held) =>
        StartMeters == 0 ? 0 : StartMeters * Math.Clamp(held / (double)Math.Min(1000, Duration), 0, 1);

    // Only for the unobserved XYZ planning fallback, never used as measured progress.
    public double PlannedRemaining(int held)
    {
        if (held >= Duration || Meters == 0) return 0;
        double full = Distance(Duration);
        if (full == 0) return 0;
        double fraction = Math.Clamp(1 - Distance(held) / full, 0, 1);
        return (Meters - StartMeters) * fraction + (StartMeters - StartAt(held));
    }

    private double Distance(int ms) => FlightSpeed.ReferenceMeters(Math.CopySign(ms / 1000d, Meters), Mode);
}
