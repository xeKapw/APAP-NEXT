using Apap.Core;

namespace Apap.Games.AzurPromilia;

// Ordinary combat only. Approach, chase and re-entry earn no distance.
// A confirmed leg counts once. If interrupted, retain only measured progress
// towards the original distance, never towards the fresh clean lap.
public sealed class SweepCircuit
{
    private const double Epsilon = 1e-6;
    private readonly Waypoint _anchor;
    private readonly WorldPoint[] _ring;
    private readonly WorldPoint[][]? _fences;
    private readonly double _length;
    private double _required, _clean, _leg, _progress;
    private WorldPoint _from;
    private int _next;
    private long? _until, _visitUntil, _fightingAt;
    private bool _granted;

    public WorldPoint Target { get; private set; }
    public bool Vertex { get; private set; }
    public bool NeedsJoin { get; private set; }
    // A confirmed clear survives the planned walk home. A boundary retreat,
    // revival or pause discards it even if the next target is also the centre.
    public bool Returning { get; set; }
    public bool FinishHere { get; }
    public int VisitSeconds { get; }
    public bool Complete => !NeedsJoin && _clean <= Epsilon;
    public bool Extra => _required <= Epsilon && !Complete;
    public bool VisitElapsed(long now) => (_fightingAt ?? now) >= _visitUntil;
    public bool Expired(long now) => now >= _until || VisitElapsed(now);
    public bool CanFinishAt(WorldPoint? fix, long now) =>
        FinishHere && (Complete || Expired(now)) && fix is { } here &&
        _anchor.Station!.Limit(_anchor.Position, here, _fences) == StationLimit.Inside;

    public void Delay(long ms)
    {
        ms = Math.Max(0, ms);
        _until += ms;
        _visitUntil += ms;
        _fightingAt += ms;
    }

    public static SweepCircuit? Create(Route route, int index, bool lastLine, bool ordinary)
    {
        var anchor = route.Points[index];
        if (!ordinary || route.Purpose != RoutePurpose.Mixed ||
            anchor.Station is not { Search: "sweep", Combat: "normal", ClosedSweep: true } area ||
            !area.HasCircuit()) return null;
        var vertices = area.DistinctVertices();
        if (vertices.Length < 2) return null;
        double length = Geometry.Length(vertices) + vertices[^1].DistanceTo(vertices[0]);
        int visit = route.FarmOrigin == "v92-farm" ? Math.Max(45, area.Seconds) : 0;
        bool finish = visit > 0 && MixedRoute.EndsAtStation(route, index, lastLine);
        return new(anchor, vertices, route.Fences, length * area.Laps, finish, visit);
    }

    private SweepCircuit(Waypoint anchor, WorldPoint[] path, WorldPoint[][]? fences, double length, bool finish, int visit)
    {
        _anchor = anchor;
        _ring = path;
        _fences = fences;
        _length = _clean = _required = length;
        FinishHere = finish;
        VisitSeconds = visit;
        Enter(path[0], 0);
    }

    public void Observe(WorldPoint fix)
    {
        if (_leg <= Epsilon || _required <= Epsilon || NeedsJoin || Complete) return;
        double t = Geometry.Project(fix, _from, Target);
        double along = _leg * t;
        if (along <= _progress || along - _progress > 16 ||
            fix.DistanceTo(Geometry.Lerp(_from, Target, t)) > 4) return;
        _progress = along;
    }

    public void Interrupted()
    {
        if (NeedsJoin) return;
        _required -= _progress;
        _progress = 0;
        NeedsJoin = true;
    }

    public Waypoint Destination()
    {
        var area = _anchor.Station!;
        var next = _ring[(_next + 1) % _ring.Length];
        // Carry forward input only across ordinary, shallow bends. Leave enough
        // room to brake before the last partial edge or a mandatory stop.
        bool pass = Vertex && _leg > 0 && _clean - _leg > 2 &&
            Route.GentleBend(_from, Target, next) &&
            area.CanStep(_anchor.Position, _from, Target, _fences) &&
            area.CanStep(_anchor.Position, Target, next, _fences) &&
            area.CanStep(_anchor.Position, _from, next, _fences);
        return new(Target.X, Target.Y, pass ? WaypointKind.Pass : WaypointKind.Stop,
            Radius: Vertex ? 2 : 1.5, Layer: _anchor.Layer);
    }

    // Start the extra allowance only after the original distance has been covered.
    // More encounters can reset clean distance, never renew this station's allowance.
    public void BeginLeg(long now)
    {
        if (VisitSeconds > 0) _visitUntil ??= now + VisitSeconds * 1000L;
        if (Extra) _until ??= now + 25000;
    }

    // v92's farm_seconds limits the patrol itself. Credit time spent fighting,
    // but grant the minimum post-fight review window only once per visit.
    public void Combat(long now, bool active)
    {
        if (_visitUntil is not long deadline) return;
        if (active) _fightingAt ??= now;
        else if (_fightingAt is long since)
        {
            deadline += Math.Max(0, now - since);
            _fightingAt = null;
            if (NeedsJoin && !_granted)
            {
                deadline = Math.Max(deadline, now + 25000);
                _granted = true;
            }
            _visitUntil = deadline;
        }
    }

    public void Rejoin(WorldPoint here)
    {
        var area = _anchor.Station!;
        var center = _anchor.Position;
        if (area.Limit(center, here, _fences) != StationLimit.Inside) return;
        // Visit the interrupted edge first so equal-distance projections at a
        // crossing stay on the same branch. At a vertex use its outgoing edge.
        int best = -1;
        double distance = double.PositiveInfinity;
        WorldPoint foot = default;
        for (int i = 0; i < _ring.Length; i++)
        {
            int end = (_next + i) % _ring.Length;
            var a = _ring[(end + _ring.Length - 1) % _ring.Length];
            var b = _ring[end];
            if (a.DistanceTo(b) <= Epsilon) continue;
            var projection = Geometry.Lerp(a, b, Geometry.Project(here, a, b));
            double d = here.DistanceTo(projection);
            if (d + Epsilon >= distance || !area.CanStep(center, here, projection, _fences)) continue;
            (best, distance, foot) = (end, d, projection);
        }
        // A blocked shortcut must not bypass the planner or make an authored
        // vertex optional. Resume the pending edge through normal ground travel.
        _clean = _length;
        NeedsJoin = false;
        if (best < 0)
        {
            Enter(_ring[_next], _next);
            return;
        }
        var endPoint = _ring[best];
        double left = foot.DistanceTo(endPoint);
        if (distance > Math.Clamp(area.Soft * .22, 4, 6) && left > Epsilon)
        {
            var ahead = Geometry.Lerp(foot, endPoint, Math.Min(1, 3.5 / left));
            if (area.CanStep(center, here, ahead, _fences)) foot = ahead;
        }
        if (foot.DistanceTo(endPoint) <= Epsilon) Enter(endPoint, best);
        else
        {
            int start = (best + _ring.Length - 1) % _ring.Length;
            if (foot.DistanceTo(_ring[start]) <= Epsilon) Enter(foot, start);
            else Enter(foot, best, vertex: false);
        }
    }

    private void Enter(WorldPoint at, int index, bool vertex = true)
    {
        Target = at;
        Vertex = vertex;
        _next = index;
        _progress = _leg = 0;
    }

    public void Reached()
    {
        if (Complete || NeedsJoin) return;
        _clean -= _leg;
        _required -= _leg;
        if (Complete) return;
        if (Vertex) _next = (_next + 1) % _ring.Length;
        double edge = Target.DistanceTo(_ring[_next]);
        Vertex = edge <= _clean + Epsilon;
        _from = Target;
        _progress = 0;
        _leg = Math.Min(_clean, edge);
        Target = Vertex ? _ring[_next] : Geometry.Lerp(Target, _ring[_next], _leg / edge);
    }
}
