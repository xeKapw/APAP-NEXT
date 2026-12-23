using Apap.Core;

namespace Apap.Games.AzurPromilia;

public readonly record struct PlanarMotion(double? HorizontalSpeed, double? Course, bool? IsMoving);

internal sealed class MotionTrack(double unitsPerMeter = 1)
{
    // FarmMath's travel bearing floor and Movement's upper speed bound.
    private const double CourseDistanceM = 1.1, MaxSpeedMps = 60;
    private long _lastMs = -1, _anchorMs;
    private WorldPoint? _last;
    private WorldPoint _anchor;

    public void Reset()
    {
        _lastMs = -1;
        _last = null;
    }

    public PlanarMotion Observe(WorldPoint? position, long capturedMs)
    {
        if (capturedMs <= _lastMs) return default;
        long stepMs = capturedMs - _lastMs;
        _lastMs = capturedMs;
        if (position is not { } point || !double.IsFinite(point.X) || !double.IsFinite(point.Y))
        {
            _last = null;
            return default;
        }

        if (_last is not { } previous || stepMs > 1000)
        {
            _last = _anchor = point;
            _anchorMs = capturedMs;
            return default;
        }

        // Test each step, not just the average: a jump after a pause can look slow.
        double stepM = previous.DistanceTo(point) / unitsPerMeter;
        if (stepM >= CourseDistanceM && stepM * 1000 >= MaxSpeedMps * stepMs)
        {
            _last = null;
            return default;
        }
        _last = point;

        // Accumulate net displacement, never the path length of stationary jitter.
        long elapsedMs = capturedMs - _anchorMs;
        double distanceM = _anchor.DistanceTo(point) / unitsPerMeter;
        if (distanceM < CourseDistanceM && elapsedMs < 500) return default;

        var from = _anchor;
        _anchor = point;
        _anchorMs = capturedMs;
        if (distanceM < CourseDistanceM) return new(0, null, false);
        double speedMps = distanceM * 1000 / elapsedMs;
        return speedMps < MaxSpeedMps ? new(speedMps, Geometry.Bearing(from, point), true) : default;
    }
}
