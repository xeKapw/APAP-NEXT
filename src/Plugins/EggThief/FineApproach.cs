using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Plugins.EggThief;

// Re-estimate the response after each isolated pulse. The camera, not the character arrow,
// defines the movement axes. Do not carry the acceleration estimate across a dismount.
public sealed class FineApproach(AtlasInfo atlas, bool airborne)
{
    private const double DismountShift = .52;

    // A surveyed landing is on the ground. Release a little farther out, facing the nest.
    public static WorldPoint ReleasePoint(AtlasInfo map, WorldPoint nest, double[]? landingOffsetPx)
    {
        if (landingOffsetPx is not [var x, var y]) return nest;
        var landing = new WorldPoint(nest.X + x * map.MetersPerPixel, nest.Y + y * map.MetersPerPixel);
        double distance = map.DistanceMeters(nest, landing);
        if (distance <= 0) return nest;
        return Geometry.Lerp(nest, landing, 1 + DismountShift / distance);
    }

    private readonly Queue<(WorldPoint At, long Time)> _window = [];
    private WorldPoint? _last;
    private WorldPoint? _probeStart;
    private static readonly string[][] Directions = [
        ["forward"], ["forward", "right"], ["right"], ["backward", "right"],
        ["backward"], ["backward", "left"], ["left"], ["forward", "left"]
    ];
    private double _rate = airborne ? 7.5 : 4;
    private int _lastMs;
    private double _axis;
    private double? _observedCamera;

    public WorldPoint? Stable(WorldPoint p, long time, double spread)
    {
        if (_window.TryPeek(out var first) && time - first.Time > 1250) _window.Clear();
        _window.Enqueue((p, time));
        if (_window.Count > 3) _window.Dequeue();
        if (_window.Count != 3 || time - _window.Peek().Time < 85) return null;
        double Median(IEnumerable<double> values) => values.Order().ElementAt(1);
        var center = new WorldPoint(Median(_window.Select(i => i.At.X)), Median(_window.Select(i => i.At.Y)));
        if (_window.Any(i => atlas.DistanceMeters(i.At, center) > spread)) return null;
        if (_last is { } start)
        {
            double meters = atlas.DistanceMeters(start, center);
            if (meters is > .24 and < 4)
            {
                _rate = .6 * _rate + .4 * Math.Clamp(1000 * meters / _lastMs, 2, airborne ? 18 : 9);
                _observedCamera = Geometry.Bearing(start, center) - _axis;
            }
            // Several very short W pulses can each be below the noise floor.
            if (_probeStart is { } probe && atlas.DistanceMeters(probe, center) is > .3 and < 3)
            {
                _observedCamera = Geometry.Bearing(probe, center);
                _probeStart = null;
            }
            _last = null;
        }
        return center;
    }

    public void Clear() => _window.Clear();

    // The measured dismount shift follows the character arrow, even after a camera turn.
    // Keep the original error budget on the predicted landing, never widen it for side drift.
    public bool AlignedLanding(double distance, double bearing, double? camera, double? heading, bool narrow)
    {
        if (!airborne || heading is not double forward || camera is not double view ||
            Math.Abs(Geometry.Turn(view, bearing)) > 30 || distance < .45 ||
            distance > (narrow ? .84 : 1.0)) return false;
        double angle = Geometry.Turn(forward, bearing) * Math.PI / 180;
        double across = distance * Math.Sin(angle), ahead = distance * Math.Cos(angle) - DismountShift;
        double limit = narrow ? .32 : .52;
        return ahead >= -.10 && across * across + ahead * ahead <= limit * limit;
    }

    // Keep a little of the final approach in front of the rider. Never move outwards
    // to manufacture this gap, and always judge landing against the actual nest.
    public WorldPoint Approach(WorldPoint here, WorldPoint nest, bool narrow)
    {
        double distance = atlas.DistanceMeters(here, nest);
        if (distance <= (narrow ? .32 : .62) || distance > 1.6) return nest;
        return Geometry.Lerp(nest, here, (narrow ? .18 : .34) / distance);
    }

    public void AfterTurn()
    {
        Clear();
        _observedCamera = null;
        _probeStart = _last = null;
    }

    public (string[] Keys, int Ms) Step(WorldPoint position, WorldPoint target, double? camera, int attempt, bool narrow)
    {
        double distance = atlas.DistanceMeters(position, target);
        double? facing = _observedCamera ?? camera;
        bool probe = facing == null;
        double turn = Geometry.Turn(facing ?? 0, Geometry.Bearing(position, target));
        int eighth = probe ? 0 : (int)Math.Round(turn / 45);
        // At the centre a blind forward tap can carry the player past a branch.
        // Start with a short step back, then approach the measured centre again.
        bool close = !airborne && distance <= (narrow ? .38 : .75);
        bool search = close && (distance < .18 || attempt == 0 && distance <= .38 && (probe || Math.Abs(turn) < 45));
        if (search) eighth = 4;
        if (probe && !search) _probeStart ??= position;
        else _probeStart = null;
        _axis = eighth * 45;
        _last = position;
        _window.Clear();
        _lastMs = close ? (narrow ? 30 : 40) : probe ? (narrow ? 45 : 65) :
            (int)Math.Clamp(720 * distance / _rate, narrow ? 32 : 45, airborne ? 260 : narrow ? 90 : 185);
        return (Directions[(eighth + 8) % 8], _lastMs);
    }
}
