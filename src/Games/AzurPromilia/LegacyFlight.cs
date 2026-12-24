namespace Apap.Games.AzurPromilia;

// Frozen for daily chest commands and validation of previously saved metre/second pairs.
public sealed partial class FlightSpeed
{
    private static (double Rate, double Dead) Parameters(AltitudeMode mode, bool up) =>
        mode == AltitudeMode.Smooth ? up ? (6.21, .28) : (6.06, .19) : up ? (8.74, .34) : (8.72, .36);

    private static double PulseRate(double signed) => Math.CopySign(Parameters(AltitudeMode.Stop, signed > 0).Rate, signed);

    public static double Meters(double seconds, AltitudeMode mode)
    {
        var (rate, dead) = Parameters(mode, seconds >= 0);
        return Math.CopySign(Math.Max(0, Math.Abs(seconds) - dead) * rate, seconds);
    }

    public static double Seconds(double meters, AltitudeMode mode = AltitudeMode.Stop)
    {
        var (rate, dead) = Parameters(mode, meters >= 0);
        return meters == 0 ? 0 : Math.CopySign(Math.Abs(meters) / rate + dead, meters);
    }

    public static double? PredictVerticalSpeed(int panelSpeed, VerticalDirection direction, AltitudeMode mode)
    {
        if (panelSpeed is < 300 or > 2500 || direction is not (VerticalDirection.Up or VerticalDirection.Down) ||
            mode is not (AltitudeMode.Stop or AltitudeMode.Smooth)) return null;
        double rate = Parameters(mode, direction == VerticalDirection.Up).Rate * Scale(panelSpeed);
        return direction == VerticalDirection.Up ? rate : -rate;
    }

    private bool FixedChestSpeed(long at, bool sprinting) =>
        !sprinting && _estimate is { Panel: >= 798 and <= 802, Base: null or (>= 798 and <= 802), Stacking: false }
        && !_stacking && _steps == 0 && _food == 1 && Speed(at) == 800;

    private double ChestScale(long at) => Math.Clamp(Speed(at) * _food / ReferencePanel, .55, 1.85);

    internal double ChestHold(double meters, long at, bool sprinting)
    {
        lock (_gate)
        {
            if (meters == 0 || FixedChestSpeed(at, sprinting)) return meters / 8;
            var (rate, elapsed) = Parameters(AltitudeMode.Stop, meters > 0);
            double remaining = Math.Abs(meters);
            while (true)
            {
                long t = at + (long)Math.Round(elapsed * 1000);
                double velocity = rate * ChestScale(t);
                double until = (NextBoundary(t) - t) / 1000d;
                if (remaining <= velocity * until) return Math.CopySign(elapsed + remaining / velocity, meters);
                elapsed += until;
                remaining -= velocity * until;
            }
        }
    }

    internal double ChestDelta(long start, int ms, bool up, bool sprinting)
    {
        lock (_gate)
        {
            if (FixedChestSpeed(start, sprinting)) return ms * (up ? .008 : -.008);
            double rate = PulseRate(up ? 1 : -1);
            double meters = 0;
            long t = start + (long)Math.Round(Parameters(AltitudeMode.Stop, up).Dead * 1000);
            while (t < start + ms)
            {
                long end = Math.Min(start + ms, NextBoundary(t));
                meters += (end - t) / 1000d * rate * ChestScale(t);
                t = end;
            }
            return meters;
        }
    }
}
