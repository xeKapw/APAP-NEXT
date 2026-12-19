using Apap.Core;

namespace Apap.Games.AzurPromilia;

// Copy only new measurements from the engine's rolling window. A gap starts a new stroke.
public sealed class PatrolTrail
{
    private readonly List<WorldPoint> _points = [];
    private long _count, _run;
    private int _round;
    private WorldPoint[] _snapshot = [];

    public WorldPoint[] Read(long run, int round, long count, TrackPoint[] recent)
    {
        if (run != _run || round != _round || count < _count)
        {
            _points.Clear();
            _snapshot = [];
            _run = run;
            _round = round;
            _count = 0;
        }
        if (_count == count) return _snapshot;
        long delta = count - _count;
        _count = count;
        int previous = _points.Count;
        if (delta > recent.Length) _points.Clear();
        for (int i = (int)Math.Max(0, recent.Length - delta); i < recent.Length; i++)
        {
            var point = new WorldPoint(recent[i].X, recent[i].Y);
            if (_points.Count == 0 || _points[^1] != point) _points.Add(point);
        }
        if (delta <= recent.Length && previous == _points.Count) return _snapshot;
        if (_points.Count > 4096) _points.RemoveRange(0, _points.Count - 4096);
        return _snapshot = _points.ToArray();
    }
}
