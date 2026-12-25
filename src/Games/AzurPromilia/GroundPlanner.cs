using Apap.Core;

namespace Apap.Games.AzurPromilia;

public sealed class GroundPlanner
{
    private readonly AtlasInfo _atlas;
    private readonly WorldPoint[][] _fences;
    private readonly Segments? _terrainWalls;
    private readonly int _groundLayer;
    private readonly bool _flight;
    private readonly bool _mixedGround;
    private readonly Segments? _fenceEdges;
    private readonly Segments? _roads;
    private readonly NavMeshPack? _navMesh;
    internal GroundLayers? Layers { get; }
    private static readonly (int X, int Y)[] Steps =
        [(1, 0), (0, 1), (-1, 0), (0, -1), (1, 1), (1, -1), (-1, -1), (-1, 1)];

    public GroundPlanner(AtlasInfo atlas, Route route, NavMeshPack? navMesh = null, bool executing = false)
    {
        _atlas = atlas;
        _flight = route.Flight;
        _mixedGround = !_flight && route.Purpose == RoutePurpose.Mixed;
        var layers = _mixedGround && navMesh?.Layers is { } grid && grid.Matches(atlas) ? grid : null;
        _navMesh = _flight || !executing && _mixedGround && layers == null ? null : navMesh;
        _fences = route.Fences ?? [];
        _groundLayer = route.Points.FirstOrDefault()?.Layer ?? 0;
        List<(WorldPoint A,WorldPoint B)> walls = [], roads = [];
        _navMesh?.AddGroundLines(atlas, walls, roads);
        if (walls.Count > 0) _terrainWalls = new(walls.ToArray());
        walls.Clear();
        foreach (var polygon in _fences)
            for (int i = 0; i < polygon.Length; i++) walls.Add((polygon[i], polygon[(i + 1) % polygon.Length]));
        foreach (var line in _flight ? [] : route.Roads ?? [])
            for (int i = 1; i < line.Length; i++) roads.Add((line[i - 1], line[i]));
        if (walls.Count > 0) _fenceEdges = new(walls.ToArray());
        if (roads.Count > 0) _roads = new(roads.ToArray());
        if (layers != null) Layers = new(atlas, navMesh!, layers, Clear, p => OnRoad(p, 1.3));
    }

    // A fight borrows the measured floor, never the navigation cursor or its temporary obstacles.
    internal GroundLayers? CombatLayers() =>
        !_flight && _navMesh?.Layers is { } grid && grid.Matches(_atlas)
            ? new(_atlas, _navMesh, grid, Clear, p => OnRoad(p, 1.3)) : null;

    public RoutePlan Plan(Route route, CancellationToken token = default)
    {
        List<Leg> legs = [], circuits = [];
        double length = 0;
        int n = route.Points.Length;
        bool mixed = route.Purpose == RoutePurpose.Mixed;
        double? floor = null;
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            var a = route.Points[i];
            if (a.Teleport != null || a.Height.HasValue) floor = a.Height;
            if (a.Station is { } station && station.HasCircuit())
            {
                var lap = (station with { Laps = 1 }).Circuit(a.Position).ToArray();
                var previous = a.Position;
                for (int k = 0; k < lap.Length; k++)
                {
                    var target = lap[k];
                    bool returning = k == lap.Length - 1;
                    var section = Layers?.Find(previous, target, returning ? a.Radius : 3, null, token,
                        false, floor, returning ? a.Height : null) ?? Find(previous, target, token);
                    floor = section.Length == 0 ? null : Layers?.PlannedHeight;
                    bool connector = station.ClosedSweep && (k == 0 || returning);
                    length += Geometry.Length(section) * (connector ? 1 : station.Laps);
                    circuits.Add(new(i, i, section.Length == 0 ? [previous, target] : section,
                        section.Length == 0, a.Layer, Travel.Ground, Circuit: true));
                    previous = target;
                }
            }
            if (n < 2 || !route.Loop && i == n - 1) break;
            var b = route.Points[j];
            // A flight interrupts ground continuity. Start afresh at its landing.
            WorldPoint[] path;
            if (!mixed) path = Connect(a, b, token);
            else if (b.DirectGround && b.Travel == Travel.Ground && b.Teleport == null)
            {
                path = Clear(a.Position, b.Position) ? [a.Position, b.Position] : [];
                floor = null;
            }
            else if (Layers != null && b.Travel == Travel.Ground && b.Teleport == null)
            {
                path = Layers.Find(a.Position, b.Position, b.Radius, null, token, false, floor ?? a.Height, b.Height);
                floor = Layers.PlannedHeight;
            }
            else if (_fences.Length > 0 && b.Travel == Travel.Ground && b.Teleport == null)
                path = Find(a.Position, b.Position, token);
            else
            {
                path = b.Teleport == null && _fences.Any(f => Geometry.Inside(a.Position, f) ||
                    Geometry.Crosses(a.Position, b.Position, f)) ? [] : [a.Position, b.Position];
                floor = null;
            }
            length += Geometry.Length(path);
            legs.Add(new(i, j, path, path.Length == 0, b.Layer, b.Travel));
        }
        FarmAction[][]? steps = null;
        int? issue = null;
        if (mixed || route.FlightReference != null)
        {
            bool spatial = mixed && MixedRoute.SpatialFlight(route);
            steps = new FarmAction[n][];
            for (int i = 0; i < n; i++)
            {
                steps[i] = mixed ? MixedRoute.Steps(route, i) : RouteMovement.Steps(route, i);
                if (mixed && issue == null && !MixedRoute.HeightSupported(route, i, steps[i], spatial)) issue = i;
            }
        }
        return new([.. legs], length, steps, circuits.Count == 0 ? null : [.. circuits], issue);
    }

    public WorldPoint[] SuggestSpawnCircuit(Waypoint point, CancellationToken token)
    {
        if (point.Station is not { } area || Layers == null) return [];
        int radius = (int)Math.Round(20 * _atlas.UnitsPerMeter);
        var local = area with { Soft = radius, Laps = 1 };
        var ring = SuggestCircuit(point with { Station = local }, token);
        if (ring.Length != 0) return ring;
        // A single blocked vertex can rule out all three octagons at the edge of a path.
        // Check an offset four-corner circuit with the same segment and return checks.
        var corners = Enumerable.Range(0, 4).Select(i => Geometry.Offset(point.Position, i * 90 + 22.5, radius)).ToArray();
        return SuggestCircuit(point with { Station = local with { Inner = corners } }, token);
    }

    public WorldPoint[] SuggestCircuit(Waypoint point, CancellationToken token = default, double inset = .4)
    {
        if (point.Station is not { } area || area.Search == "rotate") return [];
        var center = point.Position;
        if (area.Inner == null && area.Soft == 0) return [];
        var boundary = area.Inner ?? Enumerable.Range(0, 8).Select(i => Geometry.Offset(center, i * 45, area.Soft)).ToArray();
        foreach (double scale in new[] { 1 - inset, (1 - inset) * .75, (1 - inset) * .5 })
        {
            var ring = boundary.Select(v => Geometry.Lerp(center, v, scale)).Distinct().ToArray();
            if (ring.Length < 3 || !Geometry.Inside(center, ring)) continue;
            var candidate = area with { Sweep = ring, Laps = 1, ClosedSweep = true };
            var from = center;
            double? floor = point.Height;
            bool connected = true;
            foreach (var to in candidate.Circuit(center))
            {
                if (!Within(to) || !_atlas.Contains(to) || !CanStand(to) ||
                    !Fits(Layers?.Find(from, to, 0, null, token, false, floor, to == center ? point.Height : null) ?? Find(from, to, token)))
                {
                    connected = false;
                    break;
                }
                floor = Layers?.PlannedHeight;
                from = to;
            }
            if (connected) return ring;
        }
        return [];

        bool Within(WorldPoint p) => !FarmStation.Outside(area.Inner, area.Soft, center, p);

        bool Fits(WorldPoint[] path)
        {
            if (path.Length < 2 || !path.All(Within)) return false;
            for (int i = 1; i < path.Length; i++)
            {
                var a = path[i-1];
                var b = path[i];
                if (!Clear(a, b) || Geometry.Crosses(a, b, area.Inner)) return false;
            }
            return true;
        }
    }

    public WorldPoint[] Connect(Waypoint a, Waypoint b, CancellationToken token = default)
    {
        if (!(_flight ? Route.LevelFlightLeg(a, b, _groundLayer) : Route.GroundLeg(a, b, _groundLayer))) return [];
        return Find(a.Position, b.Position, token);
    }

    public bool Reaches(Waypoint target, WorldPoint here, WorldPoint? last, double maxStep)
    {
        if (here.DistanceTo(target.Position) <= target.Radius)
        {
            // A centre can sit closer to a polygon edge than the minimum
            // walking tolerance. Never re-arm combat from outside that edge.
            if (_mixedGround && target.Station is { } area &&
                area.Limit(target.Position, here, _fences) != StationLimit.Inside) return false;
            return Clear(here, target.Position) && Layers?.Matches(target) != false;
        }
        return target.Kind == WaypointKind.Pass && last is { } prior &&
            Geometry.Crossed(prior, here, target.Position, target.Radius, maxStep) &&
            Clear(prior, here) && Clear(here, target.Position) && Layers?.Matches(target) != false;
    }

    // A measured position can rejoin only the adjacent leg. Never search ahead across a bend or an action.
    public bool CanRejoinFlight(Route route, int index, WorldPoint here)
    {
        if (!_flight || index >= route.Points.Length - 1 || !route.CanContinueMoving(index)) return false;
        var point = route.Points[index];
        if (point.Travel != Travel.Air || point.AltitudeSeconds != 0 || point.HoldTarget != null ||
            !Route.LevelFlightLeg(route.Points[index - 1], point, _groundLayer)) return false;
        var next = route.Points[index + 1].Position;
        return Geometry.Distance(here, route.Points[index - 1].Position, point.Position) <= point.Radius
            && Clear(here, next) && Geometry.Distance(point.Position, here, next) <= point.Radius;
    }

    public bool Clear(WorldPoint a, WorldPoint b)
    {
        if (!_atlas.Contains(a) || !_atlas.Contains(b)) return false;
        if (_terrainWalls?.Touches(a, b) == true || _fenceEdges?.Touches(a, b) == true) return false;
        return !Excluded(a);
    }

    internal bool Excluded(WorldPoint p)
    {
        foreach (var polygon in _fences)
            if (Geometry.Inside(p, polygon)) return true;
        return false;
    }

    // Only the measured escape may cross an exclusion edge, and only outwards.
    internal bool ExitSegment(WorldPoint a, WorldPoint b)
    {
        if (!_atlas.Contains(a) || !_atlas.Contains(b) || _terrainWalls?.Touches(a, b) == true) return false;
        foreach (var polygon in _fences)
            if (Geometry.Crosses(a, b, polygon) && !Geometry.LeavesOnly(a, b, polygon)) return false;
        return true;
    }

    internal WorldPoint? ExitZone(WorldPoint here, WorldPoint? blocked, CancellationToken token)
    {
        bool Safe(WorldPoint p) => Clear(p, p) && !(blocked?.DistanceTo(p) < 1.4);
        if (Layers != null) return Layers.ExitZone(here, Safe, ExitSegment, token);
        for (int distance = 1; distance <= 32; distance++)
        {
            token.ThrowIfCancellationRequested();
            for (int angle = 0; angle < 360; angle += 15)
            {
                var p = Geometry.Offset(here, angle, distance);
                if (Safe(p) && ExitSegment(here, p) && CanStand(p) &&
                    (_navMesh == null || _navMesh.CheckSegment(_atlas, here, p, true, false))) return p;
            }
        }
        return null;
    }

    private bool OnRoad(WorldPoint p, double radius) => _roads?.Touches(p, p, radius) == true;

    private bool CanStand(WorldPoint p) =>
        Layers?.CanStand(p) ?? (_navMesh == null || _navMesh.IsWalkable(_atlas, p) || _navMesh.HasOutsideLines(_atlas, p));

    // A balanced bounding volume hierarchy shared by hard intersections and road proximity queries.
    // Long segments belong to one leaf even when they cross the entire atlas.
    private sealed class Segments
    {
        private readonly double _left, _right, _top, _bottom;
        private readonly Segments? _lo, _hi;
        private readonly (WorldPoint A, WorldPoint B)[]? _leaf;

        public Segments(Span<(WorldPoint A, WorldPoint B)> segments)
        {
            _left = _right = segments[0].A.X;
            _top = _bottom = segments[0].A.Y;
            foreach (var (a,b) in segments)
            {
                _left = Math.Min(_left, Math.Min(a.X,b.X));
                _right = Math.Max(_right, Math.Max(a.X,b.X));
                _top = Math.Min(_top, Math.Min(a.Y,b.Y));
                _bottom = Math.Max(_bottom, Math.Max(a.Y,b.Y));
            }
            if (segments.Length <= 8)
            {
                _leaf = segments.ToArray();
                return;
            }
            if (_right - _left > _bottom - _top)
                segments.Sort(static (r,s) => (r.A.X + r.B.X).CompareTo(s.A.X + s.B.X));
            else segments.Sort(static (r,s) => (r.A.Y + r.B.Y).CompareTo(s.A.Y + s.B.Y));
            int half = segments.Length / 2;
            _lo = new(segments[..half]);
            _hi = new(segments[half..]);
        }

        public bool Touches(WorldPoint p, WorldPoint q, double radius = 0)
        {
            if (Math.Max(p.X,q.X) < _left - radius || Math.Min(p.X,q.X) > _right + radius ||
                Math.Max(p.Y,q.Y) < _top - radius || Math.Min(p.Y,q.Y) > _bottom + radius) return false;
            if (_leaf == null) return _lo!.Touches(p,q,radius) || _hi!.Touches(p,q,radius);
            foreach (var (a,b) in _leaf)
                if (radius == 0 ? Geometry.Intersects(p,q,a,b) : Geometry.Distance(p,a,b) <= radius)
                    return true;
            return false;
        }
    }

    // Obstacles come from the caller and never change stored geometry.
    public WorldPoint[] Find(WorldPoint start, WorldPoint goal, CancellationToken token = default,
        IReadOnlyList<WorldPoint>? obstructions = null, Waypoint? liveTarget = null)
    {
        token.ThrowIfCancellationRequested();
        if (liveTarget is { DirectGround: true, Travel: Travel.Ground } && _mixedGround)
            return Clear(start, goal) ? [start, goal] : [];
        if (Layers != null)
            return Layers.Find(start, goal, liveTarget?.Radius ?? 0, obstructions, token, liveTarget != null,
                goalHeight: liveTarget?.Height);
        // Live steering and rejoining call Find directly. Ground snapping and A* cannot describe flight.
        if (_flight) return Clear(start, goal) ? [start, goal] : [];
        if (!_atlas.Contains(start) || !_atlas.Contains(goal)) return [];
        foreach (var fence in _fences)
            if (Geometry.Inside(start, fence) || Geometry.Inside(goal, fence)) return [];

        var planStart = start;
        var planGoal = goal;
        bool NoBarrier(WorldPoint p, WorldPoint q) =>
            obstructions?.Any(o => Geometry.Distance(o, p, q) < 1.4) != true &&
            _terrainWalls?.Touches(p, q) != true && _fenceEdges?.Touches(p, q) != true;
        bool CanSnap(WorldPoint p, WorldPoint q) => _atlas.Contains(q) && NoBarrier(p, q);
        bool allowOutside = _navMesh != null &&
            (_navMesh.HasOutsideLines(_atlas, start) || _navMesh.HasOutsideLines(_atlas, goal));
        if (_navMesh != null)
        {
            if (!CanStand(planStart))
            {
                if (_navMesh.SnapWalkable(_atlas, planStart, 10, CanSnap) is not { } snappedStart) return [];
                planStart = snappedStart;
            }
            if (!CanStand(planGoal))
            {
                if (_navMesh.SnapWalkable(_atlas, planGoal, 10, CanSnap) is not { } snappedGoal) return [];
                planGoal = snappedGoal;
            }
        }

        bool Traversable(WorldPoint p, WorldPoint q, bool shortcut = false) =>
            NoBarrier(p, q) && (_navMesh == null || _navMesh.CheckSegment(_atlas, p, q, shortcut, allowOutside));

        WorldPoint[] WithEndpoints(List<WorldPoint> path)
        {
            // Replacing a snapped endpoint after simplification can cut straight through a wall.
            if (planStart != start) path.Insert(0, start);
            if (planGoal != goal) path.Add(goal);
            return [.. path];
        }

        bool hasRoads = _roads != null || _navMesh != null;
        double distance = planStart.DistanceTo(planGoal);
        if ((!hasRoads || distance < 5) && Traversable(planStart, planGoal, true))
            return WithEndpoints([planStart, planGoal]);

        double width = _atlas.Width * _atlas.MetersPerPixel;
        double height = _atlas.Height * _atlas.MetersPerPixel;
        // Use a fine local grid first. A second, wider grid searches beyond long hard fences.
        double margin = Math.Clamp(distance * .4, 22, 120);
        for (int stage = 0; stage < 2; stage++)
        {
            double size = stage == 0 ? margin : Math.Max(width, height);
            double left = Math.Max(0, Math.Min(planStart.X, planGoal.X) - size);
            double top = Math.Max(0, Math.Min(planStart.Y, planGoal.Y) - size);
            double right = Math.Min(width, Math.Max(planStart.X, planGoal.X) + size);
            double bottom = Math.Min(height, Math.Max(planStart.Y, planGoal.Y) + size);
            double baseCell = _navMesh == null ? 1 : _navMesh.CellMeters * _navMesh.Scale * _atlas.MetersPerPixel;
            double cell = Math.Max(baseCell, Math.Max(right - left, bottom - top) / 550);
            int cols = (int)Math.Ceiling((right - left) / cell);
            int rows = (int)Math.Ceiling((bottom - top) / cell);

            int Index(WorldPoint p) => Math.Clamp((int)((p.Y - top) / cell), 0, rows - 1) * cols
                + Math.Clamp((int)((p.X - left) / cell), 0, cols - 1);
            int first = Index(planStart), last = Index(planGoal);
            WorldPoint Center(int index) => index == first ? planStart : index == last ? planGoal :
                new(left + (index % cols + .5) * cell, top + (index / cols + .5) * cell);
            if (first == last) return Traversable(planStart, planGoal) ? WithEndpoints([planStart, planGoal]) : [];

            var open = new PriorityQueue<int, double>();
            var came = new int[rows * cols];
            var cost = new double[came.Length];
            var weight = new double[came.Length];
            var visited = new bool[came.Length];
            Array.Fill(cost, double.PositiveInfinity);
            cost[first] = 0;
            open.Enqueue(first, 0);
            const double roadWeight = .58;
            int seen = 0;
            while (open.TryDequeue(out int index, out _))
            {
                if (visited[index]) continue;
                visited[index] = true;
                if ((seen++ & 63) == 0) token.ThrowIfCancellationRequested();
                if (index == last)
                {
                    List<WorldPoint> points = [planGoal];
                    var at = last;
                    while (at != first)
                    {
                        at = came[at];
                        points.Add(Center(at));
                    }
                    points.Reverse();
                    List<WorldPoint> simplified = [planStart];
                    int a = 0;
                    while (a < points.Count - 1)
                    {
                        int b = a + 1;
                        bool useRoad = OnRoad(points[b], cell * 1.3) || (_navMesh?.IsRoad(_atlas, points[b]) == true);
                        for (int c = b + 1; c < points.Count; c++)
                        {
                            bool cRoad = OnRoad(points[c], cell * 1.3) || (_navMesh?.IsRoad(_atlas, points[c]) == true);
                            if (cRoad != useRoad || !Traversable(points[a], points[c], true)) break;
                            if (useRoad && Geometry.Distance(points[b], points[a], points[c]) > cell) break;
                            var mid = Geometry.Lerp(points[a], points[c], .5);
                            if (useRoad && !OnRoad(mid, cell * 1.3) && _navMesh?.IsRoad(_atlas, mid) != true) break;
                            b = c;
                        }
                        simplified.Add(points[b]);
                        a = b;
                    }
                    return WithEndpoints(simplified);
                }

                int x = index % cols, y = index / cols;
                var p = Center(index);
                foreach (var (dx, dy) in Steps)
                {
                    int nx = x + dx, ny = y + dy;
                    if (nx < 0 || ny < 0 || nx >= cols || ny >= rows) continue;
                    int next = ny * cols + nx;
                    if (visited[next]) continue;
                    var q = Center(next);
                    if (!_atlas.Contains(q) || !Traversable(p, q)) continue;
                    if (weight[next] == 0)
                    {
                        double w = _navMesh == null || allowOutside && _navMesh.HasOutsideLines(_atlas, q)
                            ? 1 : _navMesh.StepCostMultiplier(_atlas, q);
                        if (OnRoad(q, cell * 1.3)) w = Math.Min(w, roadWeight);
                        weight[next] = w;
                    }
                    double candidate = cost[index] + p.DistanceTo(q) * weight[next];
                    if (candidate >= cost[next]) continue;
                    cost[next] = candidate;
                    came[next] = index;
                    open.Enqueue(next, candidate + q.DistanceTo(planGoal) * (hasRoads ? roadWeight : 1));
                }
            }
            if (left == 0 && top == 0 && right == width && bottom == height) break;
        }
        return [];
    }
}
