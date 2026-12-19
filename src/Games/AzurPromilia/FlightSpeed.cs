namespace Apap.Games.AzurPromilia;

public sealed record FlightEstimate(int Panel, int? Base, bool Stacking, DateTimeOffset At);

/// <summary>Shared by successive routes. Only a confirmed ground launch starts a new clock.</summary>
public sealed class FlightSpeed
{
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
        return _estimate?.Panel ?? 900;
    }

    public double Effective(long at) { lock (_gate) return Speed(at) * _food; }

    public double Duration(double seconds, AltitudeMode mode, long at, double extraMeters = 0)
    {
        lock (_gate)
        {
            if (seconds == 0 && extraMeters == 0) return 0;
            var (rate, dead) = Parameters(mode, seconds >= 0);
            double remaining = Math.Max(0, Math.Abs(seconds) - dead) * rate + extraMeters;
            double Scale(long time) => Math.Clamp(Speed(time) * _food / 900, .55, 1.85);
            // Preserve fine taps inside the measured startup region.
            if (remaining <= 0) return seconds;
            double elapsed = dead;
            // Integrate a known ten-second boundary inside a long hold once, before sending input.
            while (remaining > 0)
            {
                long t = at + (long)Math.Round(elapsed * 1000);
                double velocity = rate * Scale(t);
                double segment = remaining / velocity;
                if (!_stacking || _launch is not { } start || Stage(t) >= 3) { elapsed += segment; break; }
                double until = (start + (Stage(t) + 1) * 10000 - t) / 1000d;
                if (segment <= until) { elapsed += segment; break; }
                elapsed += until;
                remaining -= velocity * until;
            }
            return Math.CopySign(Math.Min(30, elapsed), seconds == 0 ? 1 : seconds);
        }
    }

    private static (double Rate, double Dead) Parameters(AltitudeMode mode, bool up) =>
        mode == AltitudeMode.Smooth ? up ? (6.21, .28) : (6.06, .19) : up ? (8.74, .34) : (8.72, .36);
}
