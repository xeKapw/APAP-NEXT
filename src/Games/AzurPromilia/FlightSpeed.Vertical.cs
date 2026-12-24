using System.Text.Json;

namespace Apap.Games.AzurPromilia;

// SW7. The editor imports the same calibration. A lease renewal keeps the original start.
public sealed partial class FlightSpeed
{
    private sealed record Calibration(double PanelPerMeterPerSecond, double MovingBonusSeconds,
        double GroundRise, double HoverLift, double StopUpOffset, double StopDownOffset,
        double MovingUpOffset, double MovingDownOffset);

    private static Calibration LoadCalibration()
    {
        using var stream = typeof(FlightSpeed).Assembly.GetManifestResourceStream("flightCalibration.json")!;
        return JsonSerializer.Deserialize<Calibration>(stream, JsonSerializerOptions.Web)!;
    }

    private static readonly Calibration Model = LoadCalibration();
    public static double GroundRise => Model.GroundRise;
    public static double HoverLift => Model.HoverLift;
    internal static double ForwardAtReference => Rate(AltitudeMode.Smooth);

    private static double Rate(AltitudeMode mode) => ReferencePanel / Model.PanelPerMeterPerSecond /
        (mode == AltitudeMode.Smooth ? Math.Sqrt(2) : 1);

    public static double? VerticalRate(int panelSpeed, VerticalDirection direction, AltitudeMode mode)
    {
        if (panelSpeed is < 300 or > 2500 || direction is not (VerticalDirection.Up or VerticalDirection.Down) ||
            mode is not (AltitudeMode.Stop or AltitudeMode.Smooth)) return null;
        double rate = Rate(mode) * (panelSpeed / (double)ReferencePanel);
        return direction == VerticalDirection.Up ? rate : -rate;
    }

    public static double ReferenceMeters(double seconds, AltitudeMode mode)
    {
        double bonus = mode == AltitudeMode.Smooth ? Model.MovingBonusSeconds * Math.Min(1, Math.Abs(seconds)) : 0;
        return Math.CopySign((Math.Abs(seconds) + bonus) * Rate(mode), seconds);
    }

    public static double ReferenceSeconds(double meters, AltitudeMode mode = AltitudeMode.Stop)
    {
        double t = Math.Abs(meters) / Rate(mode);
        double bonus = mode == AltitudeMode.Smooth ? Model.MovingBonusSeconds : 0;
        return Math.CopySign(t <= 1 + bonus ? t / (1 + bonus) : t - bonus, meters);
    }

    public double VerticalDelta(long startMs, long fromMs, long toMs, VerticalDirection direction, AltitudeMode mode)
    {
        lock (_gate)
        {
            double meters = 0;
            for (long t = Math.Max(fromMs, startMs); t < toMs;)
            {
                long end = Math.Min(toMs, NextBoundary(t));
                meters += (ReferenceMeters((end - startMs) / 1000d, mode) - ReferenceMeters((t - startMs) / 1000d, mode))
                    * Speed(t) * _food / ReferencePanel;
                t = end;
            }
            return direction == VerticalDirection.Up ? meters : -meters;
        }
    }

    public double ForMeters(double meters, AltitudeMode mode, long at)
    {
        lock (_gate)
        {
            double remaining = Math.Abs(meters);
            double completed = 0;
            for (long t = at; ; t = NextBoundary(t))
            {
                double scale = Speed(t) * _food / ReferencePanel;
                long end = NextBoundary(t);
                double goal = completed + remaining / scale;
                if (end == long.MaxValue) return Math.CopySign(ReferenceSeconds(goal, mode), meters);
                double boundary = ReferenceMeters((end - at) / 1000d, mode);
                if (goal <= boundary) return Math.CopySign(ReferenceSeconds(goal, mode), meters);
                remaining -= (boundary - completed) * scale;
                completed = boundary;
            }
        }
    }

    private static double FormatOffset(double seconds, AltitudeMode mode)
    {
        // Only authored seconds retain format offsets. Live displacement integrates the entire hold.
        double offset = mode == AltitudeMode.Smooth
            ? seconds > 0 ? Model.MovingUpOffset : Model.MovingDownOffset
            : seconds > 0 ? Model.StopUpOffset : Model.StopDownOffset;
        return Math.Min(offset, Math.Abs(seconds));
    }

    internal static double TimedSeconds(double seconds, AltitudeMode mode, double scale)
    {
        double offset = FormatOffset(seconds, mode);
        return Math.CopySign(offset + (Math.Abs(seconds) - offset) / Math.Clamp(scale, .55, 1.85), seconds);
    }

    public double Duration(double seconds, AltitudeMode mode, long at, double extraMeters = 0)
    {
        double elapsed = FormatOffset(seconds, mode);
        double remaining = Math.Abs(seconds) - elapsed;
        lock (_gate)
        {
            if (NextBoundary(at) == long.MaxValue && extraMeters == 0)
                return TimedSeconds(seconds, mode, Speed(at) * _food / ReferencePanel);
            while (remaining > 0)
            {
                long t = at + (long)Math.Round(elapsed * 1000);
                double scale = Math.Clamp(Speed(t) * _food / ReferencePanel, .55, 1.85);
                long boundary = NextBoundary(t);
                double until = boundary == long.MaxValue ? double.PositiveInfinity : (boundary - t) / 1000d;
                if (remaining <= until * scale) { elapsed += remaining / scale; break; }
                remaining -= until * scale;
                elapsed += until;
            }
            if (extraMeters > 0)
                elapsed += ForMeters(extraMeters, mode, at + (long)Math.Round(elapsed * 1000));
            return Math.CopySign(elapsed, seconds);
        }
    }

    public double? DurationForDistance(double delta, AltitudeMode mode, long at)
    {
        double hold = ForMeters(delta, mode, at);
        return Math.Abs(hold) <= MaxHoldSeconds ? hold : null;
    }

    internal bool FitsHold(double meters, AltitudeMode mode, long at) =>
        DurationForDistance(meters, mode, at).HasValue;

    internal static bool MatchesMeters(double amount, double seconds, AltitudeMode mode) =>
        Math.Abs(seconds) <= MaxReferenceSeconds &&
        (Math.Abs(ReferenceSeconds(amount, mode) - seconds) <= 1e-6 ||
         Math.Abs(Seconds(amount, mode) - seconds) <= 1e-6);
}
