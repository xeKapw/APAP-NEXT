using Apap.Core;

namespace Apap.Games.AzurPromilia;

internal sealed partial class GroundLayers
{
    // Only measured fixes, including combat displacement. Never store a planned step here.
    private readonly List<WorldPoint> _trail = new(16);

    internal bool StartMatches(Waypoint start) =>
        start.Height is double height && Nearest(CellAt(start.Position), height) is { } node &&
        Math.Abs(Height(node) - height) <= 2;

    internal void TrackGround(WorldPoint here)
    {
        Observe(here);
        if (!clear(here, here)) return;
        if (_trail.Count > 0)
        {
            double distance = _trail[^1].DistanceTo(here);
            if (distance < 1) return;
            if (distance > 6 || !clear(_trail[^1], here)) _trail.Clear();
        }
        if (_trail.Count == 16) _trail.RemoveAt(0);
        _trail.Add(here);
    }

    internal WorldPoint? ExitZone(WorldPoint here, Func<WorldPoint, bool> safe,
        Func<WorldPoint, WorldPoint, bool> allowed, CancellationToken token)
    {
        Observe(here);
        var cell = CellAt(here);
        var origin = _current;
        bool Reachable(WorldPoint p) => allowed(here, p) &&
            (origin == null || grid.Trace(origin.Value, CellAt(p)) != null);
        for (int i = _trail.Count - 1; i >= 0; i--)
        {
            var back = _trail[i];
            if (here.DistanceTo(back) is >= .8 and <= 6 && safe(back) && Reachable(back)) return back;
        }

        // Search the local connected floor for an exit, without using the task
        // destination as a shortcut through the forbidden area.
        WorldPoint At(Cell c) => c == cell ? here : World(c);
        bool Edge(Cell a, Cell b) => allowed(At(a), At(b));
        bool Outside(Node n) => n.Point != cell && safe(World(n.Point));
        var origins = origin is { } known && known.Point == cell ? [known] :
            Enumerable.Range(0, grid.At(cell).Length).Select(i => new Node(cell, i)).ToArray();
        foreach (var start in origins)
        {
            var path = grid.Search(start, cell, Outside, Edge, token, out _, margin: 32);
            for (int i = path.Length - 1; i > 0; i--)
            {
                var p = World(path[i].Point);
                if (grid.Trace(start, path[i].Point) != path[i] || !allowed(here, p)) continue;
                if (_offBranch && !Reachable(p)) continue;
                return p;
            }
        }
        return null;
    }

    // A recovery step is a steering target only. Replan from the next measured fix.
    internal WorldPoint? Exit(WorldPoint here, Waypoint target, CancellationToken token, out string reason,
        WorldPoint? blocked = null)
    {
        token.ThrowIfCancellationRequested();
        reason = "";
        var from = CellAt(here);
        var goal = CellAt(target.Position);
        if (!clear(here, here) || !clear(target.Position, target.Position)) return null;
        var floor = target.Height is double z ? Nearest(goal, z) : null;
        bool Reaches(Node n) => n.Point == goal && (!target.Height.HasValue || n == floor);
        bool Edge(Cell a, Cell b) => Segment(World(a), b == goal ? target.Position : World(b));
        if (_current is { } prior)
        {
            // Only step out onto exposed ground. An overhead surface at the destination
            // would make an XY observation ambiguous. Never add a reverse uphill link.
            foreach (var step in Cell.Steps.AsSpan(0, 4))
            for (int i = 1; i <= 2; i++)
            {
                var edge = i == 1 ? from : from + step;
                var q = edge + step;
                if (grid.At(q) is not [{ Kind: >= 3, Links: not 0 } landing]) continue;
                var to = World(q);
                if (blocked is { } obstacle && obstacle.DistanceTo(to) < 1.4 || !Segment(here, to)) continue;
                var next = new Node(q, 0);
                if (_offBranch)
                {
                    if (i == 2 && !grid.At(edge).Any(l => l.Kind >= 3 && Math.Abs(l.Height - landing.Height) <= 1.8)) continue;
                    // A pillar can hide the last floor. Require a local connection back
                    // to it, even when the straight trace runs through the pillar.
                    if (grid.Search(prior, q, n => n == next, Edge, token, out _, margin: 4).Length == 0) continue;
                }
                else
                {
                    if (grid.Trace(prior, edge) is not { } lip || grid.Trace(lip, q) != null ||
                        Height(lip) - landing.Height is <= 1.8 or > 10) continue;
                }
                if (grid.Search(next, goal, Reaches, Edge, token, out _).Length == 0) continue;
                reason = _offBranch ? "rejoin" : "down";
                return to;
            }
        }
        // Walk back one recorded segment at a time, including samples in a missing cell.
        while (_trail.Count > 0)
        {
            var back = _trail[^1];
            _trail.RemoveAt(_trail.Count - 1);
            double distance = here.DistanceTo(back);
            if (distance < .8) continue;
            if (distance > 6 || !Segment(here, back) || blocked is { } stop && stop.DistanceTo(back) < 1.4) break;
            reason = "back";
            return back;
        }
        return null;
    }

    internal bool Rejoined(WorldPoint here, WorldPoint aim)
    {
        var c = CellAt(here);
        if (here.DistanceTo(aim) > 2 || !clear(here, aim)) return false;
        if (grid.At(c) is not [{ Kind: >= 3, Links: not 0 }]) return false;
        if (grid.Trace(new(c, 0), CellAt(aim)) == null) return false;
        _current = new(c, 0);
        _trail.Clear();
        _offBranch = false;
        return true;
    }
}
