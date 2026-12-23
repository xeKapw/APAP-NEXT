namespace Apap.Games.AzurPromilia;

public sealed record FlightEstimate(int Panel, int? Base, bool Stacking, DateTimeOffset At);

/// <summary>Shared by successive routes. Only a confirmed ground launch starts a new clock.</summary>
public sealed class FlightSpeed
{
    public const int ReferencePanel = 900;
    // Reserve room for the slowest supported panel and hover compensation in an Int32 ms budget.
    internal const double MaxHoldSeconds = int.MaxValue / 1000d;
    public const int MaxReferenceSeconds = (int)(MaxHoldSeconds * .55) - 1;
    // Horizontal component used by the route planner only.
    internal static readonly double ForwardAtReference = 9 / Math.Sqrt(2);

    private readonly Lock _gate = new();
    private FlightEstimate? _estimate;
    private long? _launch;
    private long _last = -1;
    private int _candidate, _count, _steps;
    private int? _base;
    private bool _stacking;
    private double _food = 1;
    private int _foodCount;
    private double _pendingFood;

    public FlightSpeed(FlightEstimate? saved = null)
    {
        if (saved is { Panel: >= 300 and <= 2500, Base: null or (>= 300 and <= 2500) } &&
            saved.At <= DateTimeOffset.UtcNow && saved.At >= DateTimeOffset.UtcNow.AddDays(-7) &&
            (!saved.Stacking || saved.Base is { } b && saved.Panel >= b - 2 && saved.Panel <= b * 1.15 + 2))
            _estimate = saved;
    }

    public FlightEstimate? Estimate { get { lock (_gate) return _estimate; } }

    public void Launch(long at)
    {
        lock (_gate)
        {
            _launch = at;
            _base = _estimate?.Base;
            _stacking = false;
            _steps = _count = _foodCount = 0;
            _food = 1;
            _last = -1;
        }
    }

    internal void Food(double ratio)
    {
        lock (_gate)
        {
            if (_pendingFood != ratio) { _foodCount = 0; _pendingFood = ratio; }
            if (++_foodCount >= 3 && ratio > 0) _food = ratio;
        }
    }

    private int Stage(long at) => _launch is { } start ? (int)Math.Clamp((at - start) / 10000, 0, 3) : 0;
    private static int Expected(int speed, int stage) => (int)Math.Round(speed * (1 + stage * .05));

    // Require repeated readings from distinct sampling periods. Phase prediction needs
    // two measured plateaux above a measured base, or a corroborated previous flight.
    public bool Observe(long at, int value, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (value is < 300 or > 2500 || at < _launch || _last >= 0 && at - _last < 2500) return false;
            if (_last < 0 || at - _last > 7500 || Math.Abs(value - _candidate) > 2)
            {
                _candidate = value;
                _count = 0;
            }
            _last = at;
            int stage = Stage(at);
            bool plateau = stage > 0 && _base is { } b && Math.Abs(Expected(b, stage) - value) <= 3;
            if (++_count < (plateau || _launch.HasValue && stage == 0 ? 2 : 3)) return false;
            if (_launch.HasValue && stage == 0)
            {
                _base = value;
                _stacking = _estimate is { Stacking: true, Base: { } prior } && Math.Abs(prior - value) <= 2;
            }
            else if (plateau)
            {
                _steps |= 1 << stage;
                _stacking |= (_steps & (_steps - 1)) != 0 ||
                    _estimate is { Stacking: true, Base: { } known } && known == _base;
            }
            else if (_launch == null && _estimate is { Stacking: true, Base: { } previous } &&
                Math.Abs(Expected(previous, 3) - value) <= 3)
            {
                _base = previous;
                _stacking = true;
            }
            else
            {
                // A stable disagreement is a mount change or a normal mount. A speed
                // first seen in mid-air cannot establish the unboosted base.
                _steps = 0;
                _stacking = false;
                if (_base is { } prior && Math.Abs(prior - value) > 3) _base = null;
            }
            bool changed = _estimate?.Panel != value || _estimate.Base != _base || _estimate.Stacking != _stacking;
            if (changed || _estimate == null || now - _estimate.At > TimeSpan.FromHours(1))
                _estimate = new(value, _base, _stacking, now);
            return changed;
        }
    }

    private double Speed(long at)
    {
        if (_launch != null && _base is { } b)
        {
            if (_stacking) return Expected(b, Stage(at));
            if (Stage(at) == 0 || _steps == 0) return b;
        }
        return _estimate?.Panel ?? ReferencePanel;
    }

    public double Effective(long at) { lock (_gate) return Speed(at) * _food; }

    public static double Scale(double? panel) => panel is >= 300 and <= 2500
        ? Math.Clamp(panel.Value / ReferencePanel, .55, 1.85) : 1;

    public static double? PredictVerticalSpeed(int panelSpeed, VerticalDirection direction, AltitudeMode mode)
    {
        if (panelSpeed is < 300 or > 2500 || direction is not (VerticalDirection.Up or VerticalDirection.Down) ||
            mode is not (AltitudeMode.Stop or AltitudeMode.Smooth)) return null;
        double rate = SurveyParameters(mode, direction == VerticalDirection.Up).Rate * Scale(panelSpeed);
        return direction == VerticalDirection.Up ? rate : -rate;
    }
    private long NextBoundary(long at) => _stacking && _launch is { } start && Stage(at) < 3
        ? start + (Stage(at) + 1) * 10000 : long.MaxValue;

    public double VerticalDelta(long startMs, long fromMs, long toMs, VerticalDirection direction, AltitudeMode mode) =>
        SurveyDelta(startMs, fromMs, toMs, mode, direction == VerticalDirection.Up, MeasuredRate(mode, startMs));

    internal double? DurationForDistance(double delta, AltitudeMode mode, long at, bool sprinting = false) =>
        double.IsFinite(delta) && FitsHold(delta, mode, at, sprinting)
            ? ForMeters(delta, mode, at, sprinting ? null : MeasuredRate(mode, at)) : null;

    public double Duration(double seconds, AltitudeMode mode, long at, double extraMeters = 0) =>
        SurveyDuration(seconds, mode, at, extraMeters);

    // Z1–Z3 measure net displacement after a hold. Only the fixed 800 panel
    // has been measured. A hungry or stacking mount can show the same number.
    internal static double Rate800(AltitudeMode mode) => mode == AltitudeMode.Smooth ? 5.9 : 8;

    public double? MeasuredRate(AltitudeMode mode, long at)
    {
        lock (_gate)
            return _estimate is { Panel: >= 798 and <= 802, Base: null or (>= 798 and <= 802), Stacking: false }
                && !_stacking && _steps == 0 &&
                _food == 1 && Speed(at) == 800 ? Rate800(mode) : null;
    }

    // Corrections and residuals are specified in metres, not authored seconds.
    internal double ForMeters(double meters, AltitudeMode mode, long at, double? rate) =>
        rate is { } velocity ? meters / velocity :
            SurveyDuration(Seconds(meters, mode), mode, at);

    // The 900-speed route format and the editor share this time conversion.
    // Do not re-time existing routes when refining the height estimate.
    internal double SurveyDuration(double seconds, AltitudeMode mode, long at, double extraMeters = 0) =>
        RouteHold(seconds, mode, at, extraMeters, extraMeters > 0 ? MeasuredRate(mode, at) : null);

    internal double RouteHold(double seconds, AltitudeMode mode, long at, double extraMeters, double? measuredRate)
    {
        // A hovering TP is short of the jump by a distance. Use the same
        // extra time whether sent alone or appended to a stationary climb.
        if (extraMeters > 0 && mode == AltitudeMode.Stop && seconds >= 0 && measuredRate is { } rate)
            return ScaleHold(seconds, mode, at, 0) + extraMeters / rate;
        return ScaleHold(seconds, mode, at, extraMeters);
    }

    internal bool FitsHold(double meters, AltitudeMode mode, long at, bool sprinting)
    {
        var rate = sprinting ? null : MeasuredRate(mode, at);
        return double.IsFinite(meters) && Math.Abs(ForMeters(meters, mode, at, rate)) <= MaxHoldSeconds;
    }

    // Inverse of ScaleHold for live XYZ corrections. Only the first lease pays startup loss.
    internal double SurveyDelta(long start, long from, long to, AltitudeMode mode, bool up, double? measured = null)
    {
        var (rate, dead) = measured is double fixedRate ? (fixedRate, 0d) : SurveyParameters(mode, up);
        lock (_gate)
        {
            double meters = 0;
            for (long t = Math.Max(from, start + (long)Math.Round(dead * 1000)); t < to;)
            {
                long end = Math.Min(to, NextBoundary(t));
                double scale = measured.HasValue ? Speed(t) * _food / 800d : SurveyScale(t);
                meters += (end - t) / 1000d * rate * scale;
                t = end;
            }
            return up ? meters : -meters;
        }
    }

    private double SurveyScale(long time) => Math.Clamp(Speed(time) * _food / ReferencePanel, .55, 1.85);

    private double ScaleHold(double seconds, AltitudeMode mode, long at, double extraMeters)
    {
        lock (_gate)
        {
            if (seconds == 0 && extraMeters == 0) return 0;
            var (rate, dead) = SurveyParameters(mode, seconds >= 0);
            double remaining = Math.Max(0, Math.Abs(seconds) - dead) * rate + extraMeters;
            // Preserve fine taps inside the measured startup region.
            if (remaining <= 0) return seconds;
            double elapsed = dead;
            // Integrate a known ten-second boundary inside a long hold once, before sending input.
            while (remaining > 0)
            {
                long t = at + (long)Math.Round(elapsed * 1000);
                double velocity = rate * SurveyScale(t);
                double segment = remaining / velocity;
                if (!_stacking || _launch is not { } start || Stage(t) >= 3) { elapsed += segment; break; }
                double until = (start + (Stage(t) + 1) * 10000 - t) / 1000d;
                if (segment <= until) { elapsed += segment; break; }
                elapsed += until;
                remaining -= velocity * until;
            }
            return Math.CopySign(elapsed, seconds == 0 ? 1 : seconds);
        }
    }

    public static double Meters(double seconds, AltitudeMode mode)
    {
        var (rate, dead) = SurveyParameters(mode, seconds >= 0);
        return Math.CopySign(Math.Max(0, Math.Abs(seconds) - dead) * rate, seconds);
    }

    public static double Seconds(double meters, AltitudeMode mode = AltitudeMode.Stop)
    {
        var (rate, dead) = SurveyParameters(mode, meters >= 0);
        return meters == 0 ? 0 : Math.CopySign(Math.Abs(meters) / rate + dead, meters);
    }

    internal static bool MatchesMeters(double amount, double seconds, AltitudeMode mode)
    {
        double reference = Seconds(amount, mode);
        return Math.Abs(seconds) <= MaxReferenceSeconds && Math.Abs(reference - seconds) <= 1e-6;
    }

    private static (double Rate, double Dead) SurveyParameters(AltitudeMode mode, bool up) =>
        mode == AltitudeMode.Smooth ? up ? (6.21, .28) : (6.06, .19) : up ? (8.74, .34) : (8.72, .36);
}
