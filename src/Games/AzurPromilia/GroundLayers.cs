using Apap.Core;

namespace Apap.Games.AzurPromilia;

// One per ground planner. The cached grid is shared, the measured branch never is.
internal sealed partial class GroundLayers(AtlasInfo atlas, NavMeshPack mesh, LayerGrid grid,
    Func<WorldPoint, WorldPoint, bool> clear, Func<WorldPoint, bool> road)
{
    private Node? _current;
    private double? _departure;
    private IReadOnlyList<WorldPoint>? _avoid;
    private Node[] _line = [];
    private int _cursor;
    private bool _offBranch;
    internal double? PlannedHeight { get; private set; }
    internal double? CurrentHeight => _current is { } n ? Height(n) : null;
    internal double? EndHeight => _line.Length > 0 ? Height(_line[^1]) : null;

    internal bool CanStand(WorldPoint p) => grid.At(CellAt(p)).Any(l => l.Kind >= 3 && l.Links != 0);

    // A shared search must work in both directions, without guessing a floor
    // under a bridge or letting a short XY gap hide a detour around a wall.
    internal bool ShareSpawn(WorldPoint a, WorldPoint b)
    {
        if (atlas.DistanceMeters(a, b) > 12 || !clear(a, b)) return false;
        var from = CellAt(a);
        var to = CellAt(b);
        if (grid.At(from) is not [{ Kind: >= 3, Links: not 0 } x] ||
            grid.At(to) is not [{ Kind: >= 3, Links: not 0 } y] ||
            Math.Abs(x.Height - y.Height) > 3) return false;
        return grid.Trace(new(from, 0), to) != null && grid.Trace(new(to, 0), from) != null;
    }
    private Cell CellAt(WorldPoint p)
    {
        var s = mesh.WorldToScene(atlas, p);
        return Cell.Nearest(s);
    }
    private WorldPoint World(Cell p) => mesh.SceneToWorld(atlas, new(p.X, p.Z));
    private double Height(Node n) => grid.At(n.Point)[n.Level].Height;

    public void Target(bool reset, double? departure)
    {
        if (reset)
        {
            _current = null;
            _trail.Clear();
        }
        _offBranch = false;
        _departure = departure;
        _avoid = null;
        _line = [];
        _cursor = 0;
    }

    // Prefer the last observed branch, then the local portion of the planned line.
    // No vertical observation is inferred from merely advancing the path cursor.
    public void Observe(WorldPoint p)
    {
        Cell c = CellAt(p);
        _offBranch = false;
        if (_current is { } prior && prior.Point.Distance(c) <= 12 && grid.Trace(prior, c) is { } next)
        {
            _current = next;
            if (_line.Length > 0)
            {
                for (int i = _cursor; i < Math.Min(_line.Length, _cursor + 14); i++)
                    if (_line[i] == next) { _cursor = i; break; }
            }
            return;
        }
        if (_line.Length > 0)
        {
            int first = Math.Max(0, _cursor - 2);
            for (int i = first; i < Math.Min(_line.Length, _cursor + 14); i++)
            {
                if (_line[i].Point.Distance(c) > 2 || grid.Trace(_line[i], c) is not { } link) continue;
                _current = link;
                _cursor = i;
                return;
            }
        }
        // At a pillar a lone roof is not evidence of climbing. Keep the last branch
        // until a nearby linked cell or a fresh registration.
        if (_current is { } last && last.Point.Distance(c) <= 12)
        {
            _offBranch = true;
            return;
        }
        _current = _departure is { } hint ? Nearest(c, hint) : grid.At(c) is [{ Kind: >= 3 }] ? new(c, 0) : null;
    }

    private Node? Nearest(Cell c, double height)
    {
        var layers = grid.At(c);
        int best = -1;
        for (int i = 0; i < layers.Length; i++)
            if (layers[i].Kind >= 3 && (best < 0 ||
                Math.Abs(layers[i].Height - height) < Math.Abs(layers[best].Height - height))) best = i;
        return best < 0 ? null : new Node(c, best);
    }

    private bool Segment(WorldPoint a, WorldPoint b)
    {
        if (!clear(a, b)) return false;
        if (_avoid == null) return true;
        for (int i = 0; i < _avoid.Count; i++)
            if (Geometry.Distance(_avoid[i], a, b) < 1.4) return false;
        return true;
    }

    public bool CanAim(WorldPoint p, WorldPoint aim)
    {
        if (!Segment(p, aim)) return false;
        if (_offBranch || _current is not { } from) return false;
        var cell = CellAt(aim);
        if (grid.Trace(from, cell) is not { } hit) return false;
        for (int i = Math.Max(0, _cursor - 1); i < Math.Min(_line.Length, _cursor + 30); i++)
            if (_line[i].Point == cell) return _line[i] == hit;
        return true;
    }

    public bool Matches(Waypoint target)
    {
        // A hand-drawn XY leg can intentionally span a gap in the floor data.
        if (target is { DirectGround: true, Travel: Travel.Ground, Height: null }) return true;
        if (_offBranch) return false;
        if (target.Height is not { } h) return true;
        var c = CellAt(target.Position);
        var goal = Nearest(c, h);
        if (goal == null) return false;
        if (_current is not { } from) return false;
        return grid.Trace(from, c) == goal;
    }

    public WorldPoint[] Find(WorldPoint start, WorldPoint goal, double radius, IReadOnlyList<WorldPoint>? avoid,
        CancellationToken token, bool live, double? startHeight = null, double? goalHeight = null,
        double? spawnRadius = null)
    {
        token.ThrowIfCancellationRequested();
        PlannedHeight = null;
        _avoid = avoid;
        if (!clear(start, start) || !clear(goal, goal)) return [];
        var a = CellAt(start);
        var b = CellAt(goal);
        if (live)
        {
            Observe(start);
            _line = [];
            _cursor = 0;
        }
        var known = live ? _current : startHeight is { } z ? Nearest(a, z) : null;
        var target = goalHeight is { } h ? Nearest(b, h) : null;
        Node? nearby = null;
        double nearest = spawnRadius ?? 0;
        bool Accept(Node n)
        {
            if (n.Point == b && (!goalHeight.HasValue || n == target)) return true;
            // During generation, remember the closest reachable bank if the habitat itself
            // is inaccessible. The first cell inside a large disk can be on its far edge.
            if (spawnRadius.HasValue && n.Point.Distance(b) <= nearest / atlas.UnitsPerMeter + 1)
            {
                var candidate = World(n.Point);
                double distance = candidate.DistanceTo(goal);
                if (distance <= nearest && Segment(candidate, goal)) (nearby, nearest) = (n, distance);
            }
            return false;
        }
        bool Edge(Cell x, Cell y) => Segment(x == a ? start : World(x), y == b ? goal : World(y));
        bool Road(Cell x) => road(World(x));
        var starts = new List<Node>();
        if (live && _offBranch && known is { } prior)
        {
            foreach (var step in Cell.Steps)
            {
                var q = a + step;
                if (Segment(start, World(q)) && grid.Trace(prior, q) is { } linked) starts.Add(linked);
            }
            if (starts.Count == 0) return [];
        }
        else if (known is { } located) starts.Add(located);
        else
        {
            for (int i = 0; i < grid.At(a).Length; i++)
                if (grid.Walkable(new(a, i))) starts.Add(new(a, i));
        }
        // A sub-metre map error can round an actual landing just outside the walkable polygon.
        if (starts.Count == 0 && grid.At(a).Length == 0)
            foreach (var step in Cell.Steps)
            {
                var q = a + step;
                if (!Segment(start, World(q))) continue;
                if (grid.At(q) is [{ Kind: >= 3 }]) starts.Add(new(q, 0));
            }
        if (starts.Count == 0) return [];
        double? reference = startHeight ?? (target is { } t ? Height(t) :
            grid.At(b) is [{ Kind: >= 3 } only] ? only.Height : null);
        if (starts.Count > 1 && reference is { } baseline)
            starts.Sort((x, y) => Math.Abs(Height(x) - baseline).CompareTo(Math.Abs(Height(y) - baseline)));

        Node[] best = [];
        bool straight = false;
        foreach (var origin in starts)
        {
            if (origin.Point != a || !Segment(start, goal)) continue;
            var direct = new List<Node>();
            if (grid.Trace(origin, b, direct) is not { } hit || !Accept(hit)) continue;
            best = [.. direct];
            straight = true;
            break;
        }
        if (best.Length == 0)
        {
            foreach (var origin in starts)
            {
                var nodes = grid.Search(origin, b, Accept, Edge, token, out _, Road);
                if (nodes.Length > 0 && (best.Length == 0 || nodes.Length < best.Length)) best = nodes;
            }
        }
        if (best.Length == 0 && radius > 0 && goalHeight == null)
        {
            // With no explicit height, a reachable approach inside the arrival disk is sufficient.
            bool Approach(Node n) => spawnRadius.HasValue ? n == nearby :
                World(n.Point).DistanceTo(goal) <= Math.Min(radius, 3) && Segment(World(n.Point), goal);
            if (spawnRadius.HasValue && nearby == null) return [];
            foreach (var origin in starts)
            {
                best = grid.Search(origin, b, Approach, Edge, token, out _, Road);
                if (best.Length > 0) break;
            }
        }
        if (best.Length == 0) return [];
        PlannedHeight = Height(best[^1]);
        if (live)
        {
            _line = best;
            _cursor = 0;
            _current = best[0];
            _offBranch = false;
        }

        if (straight) return [start, goal];
        // Shortcuts must reach the same node, including its local level, and respect exact fences.
        List<WorldPoint> path = [start];
        if (best[0].Point != a) path.Add(World(best[0].Point));
        int at = 0;
        while (at < best.Length - 1)
        {
            int next = at + 1;
            for (int i = at + 2; i < best.Length; i++)
            {
                if (!Segment(path[^1], World(best[i].Point)) || grid.Trace(best[at], best[i].Point) != best[i]) break;
                next = i;
            }
            if (next == best.Length - 1 && Accept(best[next]) && Segment(path[^1], goal))
            {
                path.Add(goal);
                return [.. path];
            }
            if (!Segment(path[^1], World(best[next].Point))) return [];
            path.Add(World(best[next].Point));
            at = next;
        }
        if (Accept(best[^1]))
        {
            if (path.Count > 1 && Segment(path[^2], goal)) path[^1] = goal;
            else if (Segment(path[^1], goal)) path.Add(goal);
            else return [];
        }
        else if (path.Count == 1) path.Add(World(best[0].Point));
        return [.. path];
    }
}
