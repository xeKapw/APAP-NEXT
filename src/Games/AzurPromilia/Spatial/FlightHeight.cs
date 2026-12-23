namespace Apap.Games.AzurPromilia;

// A route action is priced once. Pauses and lease renewals advance the same curve.
internal readonly record struct FlightDisplacement(double Meters, AltitudeMode Mode, int Duration, double? Rate)
{
    // Only for the unobserved XYZ planning fallback, never used as measured progress.
    public double PlannedRemaining(int held)
    {
        if (held >= Duration || Meters == 0) return 0;
        if (Rate is double rate) return Math.CopySign(rate * (Duration - held) / 1000d, Meters);
        double full = Distance(Duration);
        return full == 0 ? 0 : Meters * Math.Clamp(1 - Distance(held) / full, 0, 1);
    }

    private double Distance(int ms) => FlightSpeed.Meters(Math.CopySign(ms / 1000d, Meters), Mode);
}

/// <summary>One flight's predicted displacement. A lease is a time bound, never evidence of motion.</summary>
internal sealed class FlightHeight(FlightSpeed speed)
{
    public const double GroundRise = 5.7;
    // This offset measures the difference between launch states.
    public const double HoverLift = 6;

    internal static (double? Start, double Lift) Begin(FlightHeight? estimate, double? floor, bool airborne)
    {
        double lift = airborne ? HoverLift : 0;
        double? start = floor + GroundRise - lift;
        estimate?.Launch(airborne ? start : floor, airborne ? 0 : GroundRise);
        return (start, lift);
    }

    // A coarse legacy departure can sit inside the terrain. Never descend into the launch pad.
    internal static double DepartureGoal(double? goal, double origin, double lift, double? floor) =>
        goal == null || goal <= floor ? origin + lift : goal.Value;

    private double? _ground;
    private double _delta;
    // Independent of datum corrections and the route's requested displacement.
    internal double ExecutedMeters { get; private set; }
    internal void BeginAction() => ExecutedMeters = 0;
    private long _start, _cursor, _until;
    private VerticalDirection _direction;
    private AltitudeMode _mode;
    private FlightDisplacement? _action;
    private long _actionStart;
    private double? _relativeStart;
    private bool _published, _relativeOnly;
    internal double? Origin => _ground;
    internal double? Z => _ground + _delta;

    public bool Calibrated => _ground.HasValue;

    internal static FlightHeight? Attach(SpatialTrack track, FlightSpeed speed)
    {
        if (track.Altimeter != null) return null;
        var height = new FlightHeight(speed);
        height.Publish(track);
        return height;
    }

    internal void Publish(SpatialTrack track, Func<bool>? routeActive = null)
    {
        if (track.Altimeter != null) return;
        track.Attach(new Altimetry(Update: (_, fix, restart) =>
        {
            if (routeActive != null) return TimedReading(fix.CapturedMs, restart, fix.Flying && routeActive());
            if (restart) Reset();
            return fix.Flying ? Read(fix.CapturedMs) : default;
        }));
        track.Requested |= SpatialFields.Altitude | SpatialFields.Terrain;
    }

    // The controller needs its checkpoint to rejoin. The new capture stream cannot
    // treat that checkpoint as an observation until launch or a measured correction.
    internal AltitudeReading TimedReading(long at, bool restart, bool active)
    {
        if (restart && _published)
        {
            _relativeStart = null;
            _relativeOnly = true;
        }
        if (!active) return default;
        var reading = Preview(at, "timed");
        if (reading.DeltaZ is not double rise) return default;
        _published = true;
        if (!_relativeOnly) return reading;
        _relativeStart ??= rise;
        return reading with { Z = null, DeltaZ = rise - _relativeStart };
    }

    private void ResetPublication()
    {
        _published = _relativeOnly = false;
        _relativeStart = null;
    }

    public void Reset()
    {
        _ground = null;
        _delta = 0;
        _start = _cursor = _until = 0;
        _action = null;
        ResetPublication();
    }

    internal void Restore(double? origin, double rise)
    {
        Reset();
        _ground = origin;
        _delta = rise;
    }

    internal void Correct(double measured)
    {
        if (!double.IsFinite(measured)) return;
        ResetPublication();
        if (_ground is double origin) _delta = measured - origin;
        else _ground = measured - _delta;
    }

    public void Launch(double? ground, double? rise)
    {
        Reset();
        if (ground is double z && double.IsFinite(z) && rise is >= 0 and <= 100)
        {
            _ground = z;
            _delta = rise.Value;
        }
    }

    public void Hold(long at, int milliseconds, VerticalDirection direction, AltitudeMode mode,
        FlightDisplacement? action = null, int held = 0)
    {
        Advance(at);
        if (_until == 0 || at > _until || direction != _direction || mode != _mode)
            _start = at;
        _direction = direction;
        _mode = mode;
        _action = action;
        _actionStart = at - held;
        _cursor = at;
        // Like VerticalMotion, each renewal replaces the remaining lease.
        _until = at + milliseconds;
    }

    public void Release(long at)
    {
        Advance(at);
        _until = 0;
    }

    public void Advance(long at)
    {
        long end = Math.Min(at, _until);
        if (end <= _cursor) return;
        double meters = Displacement(_cursor, end);
        _delta += meters;
        ExecutedMeters += meters;
        _cursor = end;
    }

    private double Displacement(long from, long to)
    {
        if (_action is not { } motion) return speed.VerticalDelta(_start, from, to, _direction, _mode);
        return speed.SurveyDelta(_actionStart, from, to, _mode, _direction == VerticalDirection.Up, motion.Rate);
    }

    public AltitudeReading Read(long at)
    {
        Advance(at);
        return Preview(at, Calibrated ? "precise" : "fast");
    }

    // A captured frame may precede the release timestamp. Publication never settles a timed lease.
    internal AltitudeReading Preview(long at, string mode)
    {
        if (at < _cursor) return default;
        long end = Math.Min(at, _until);
        double rise = _delta + (end > _cursor ? Displacement(_cursor, end) : 0);
        double rate = at < _until ? Displacement(at, at + 1) * 1000 : 0;
        return new(_ground + rise, rate, rise, mode);
    }
}
