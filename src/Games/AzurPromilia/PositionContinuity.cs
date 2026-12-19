using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

public enum PositionCheck { Accept, Wait, Missing, Relocate }

/// <summary>
/// A landing prior or a single result after prolonged signal loss can guide the local search,
/// but neither may drive movement. Normal travel consumes each usable observation immediately.
/// </summary>
public sealed class PositionContinuity
{
    private readonly record struct Sample(WorldPoint Point, long At, bool Flying, bool Mounted, double Heading);

    private WorldPoint? _landing;
    private Sample? _first;
    private int _count;
    private long _source, _lastFrame = -1, _lastTime = -1, _acceptedAt;
    private int _epoch;
    private long _firstMiss, _checkingSince = -1;
    private int _misses;
    private bool _recovering;

    public WorldPoint? Position { get; private set; }
    public bool Landing => _landing.HasValue;
    public bool Wide => _misses >= 2;
    // GroundTravel holds its current input through brief flicker. Sustained loss releases it.
    public int Failures => _recovering ? Math.Max(2, _misses) : Math.Min(1, _misses);

    public void Reset(WorldPoint? landing = null)
    {
        _landing = landing;
        Position = null;
        _recovering = false;
        _lastFrame = _lastTime = _checkingSince = -1;
        _first = null;
        _misses = _count = 0;
    }

    public void RecheckAfterMap()
    {
        Reset(_landing);
        _recovering = !Landing;
    }

    public PositionCheck Check(Scene scene, long capturedMs, long source, int epoch,
        MiniFix? fix, double metersPerSecond, bool tolerateMissing)
    {
        if (_source != source || _epoch != epoch)
        {
            _source = source;
            _epoch = epoch;
            _lastFrame = _lastTime = _checkingSince = -1;
            _first = null;
            _misses = 0;
        }
        if (scene.FrameId <= _lastFrame || capturedMs <= _lastTime) return PositionCheck.Wait;
        if (capturedMs - _lastTime > 800) _first = null;
        _lastFrame = scene.FrameId;
        _lastTime = capturedMs;
        if ((Landing || _recovering) && _checkingSince < 0) _checkingSince = capturedMs;

        var heading = scene.HeadingDeg ?? double.NaN;
        double dt = Math.Clamp((capturedMs - _acceptedAt) / 1000d, 0, 3);
        if (scene is not { Page: "ap.world", Overlay: null, InCombat: false } ||
            fix is not { Ambiguous: false, Score: >= .40 and <= 1.001, Position: { } point } ||
            !double.IsFinite(point.X) || !double.IsFinite(point.Y) ||
            (_landing is { } expected && (!double.IsFinite(heading) || expected.DistanceTo(point) > 24)) ||
            (Position is { } last && last.DistanceTo(point) > 8 + dt * metersPerSecond * 2.2))
        {
            _first = null;
            if (tolerateMissing) return PositionCheck.Wait;
            if (_misses++ == 0) _firstMiss = capturedMs;
            long lost = capturedMs - _firstMiss;
            if (!Landing && _misses >= 3 && lost >= 350) _recovering = true;
            if ((_misses >= 5 && lost >= 1500) || (_misses >= 3 && lost >= 2400) ||
                (_checkingSince >= 0 && capturedMs - _checkingSince >= 2600))
                return PositionCheck.Relocate;
            return PositionCheck.Missing;
        }

        if (Landing || _recovering)
        {
            // A turn of the camera does not change the player's facing. Compare the arrow
            // across north using circular distance. During recovery allow motion while braking.
            if (_first is not { } first || first.Flying != scene.Flying || first.Mounted != scene.Mounted ||
                (Landing && Math.Abs(Math.IEEERemainder(heading - first.Heading, 360)) > 30) ||
                first.Point.DistanceTo(point) > (Landing ? 3 : 2 + (capturedMs - first.At) * .002 * metersPerSecond))
            {
                _first = new(point, capturedMs, scene.Flying, scene.Mounted, heading);
                _count = 1;
            }
            else _count++;

            if (_count < (Landing ? 3 : 2) || capturedMs - _first.Value.At < (Landing ? 80 : 40))
            {
                if (capturedMs - _checkingSince >= 2600 && !tolerateMissing) return PositionCheck.Relocate;
                return PositionCheck.Wait;
            }
        }

        Position = point;
        _acceptedAt = capturedMs;
        _recovering = false;
        _first = null;
        _checkingSince = -1;
        _landing = null;
        _misses = 0;
        return PositionCheck.Accept;
    }
}
