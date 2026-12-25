using Apap.Core;

namespace Apap.Games.AzurPromilia;

internal readonly record struct CombatMove(int Side, int Ms, bool Detour = false)
{
    public string Binding => Side == 0 ? "forward" : Side < 0 ? "left" : "right";
    public double Range => Ms > 300 ? 4 : 2.2;
}

// All distances are in map metres. The star supplies a direction, never a monster position.
internal readonly record struct CombatArea(Waypoint Point, WorldPoint[][]? Fences, WorldPoint Origin, double Radius)
{
    public bool Allows(WorldPoint from, WorldPoint to) =>
        Origin.DistanceTo(to) <= Radius && Point.Station!.CanStep(Point.Position, from, to, Fences);
}

internal sealed partial class GroundLayers
{
    internal bool CanStep(WorldPoint here, WorldPoint to) =>
        !_offBranch && _current is { } start && start.Point == CellAt(here) &&
        clear(here, to) && grid.Trace(start, CellAt(to)) != null;

    // Seek a connected approach a few metres ahead. Only the first correction is used.
    internal CombatMove? Around(CombatArea area, WorldPoint here, double yaw, WorldPoint? obstacle,
        CancellationToken cancel)
    {
        if (_offBranch || _current is not { } start || start.Point != CellAt(here)) return null;
        var ahead = Geometry.Offset(here, yaw, 5);
        var goal = CellAt(ahead);
        bool Allowed(WorldPoint a, WorldPoint b) => clear(a, b) && area.Allows(a, b) &&
            (obstacle is not { } block || Geometry.Distance(block, a, b) > .85);
        bool Edge(Cell a, Cell b) => Allowed(a == start.Point ? here : World(a), World(b));
        bool Approach(Node node) => World(node.Point).DistanceTo(ahead) <= 1.5;
        var path = grid.Search(start, goal, Approach, Edge, cancel, out _, margin: 5);
        if (path.Length < 2) return null;

        // Lock-on controls the camera. A diagonal grid edge cannot authorize an
        // unchecked strafe. Project onto one key, then trace its full travel.
        var aim = World(path[Math.Min(2, path.Length - 1)].Point);
        double turn = Geometry.Turn(yaw, Geometry.Bearing(here, aim));
        int preferred = Math.Sign(turn);
        CombatMove? best = null;
        double cost = double.PositiveInfinity;
        foreach (int key in (ReadOnlySpan<int>)[0, preferred])
        {
            var to = Geometry.Offset(here, yaw + 90 * key, 2.2);
            if (Math.Abs(turn - 90 * key) > 70 || !Allowed(here, to) ||
                grid.Trace(start, CellAt(to)) == null) continue;
            double distance = to.DistanceTo(aim);
            if (distance >= cost) continue;
            cost = distance;
            best = new(key, 260, true);
        }
        return best;
    }
}

// Per encounter. Movement is confirmed by a later position, never by sending a key.
internal sealed class CombatGround(GroundLayers? terrain, GroundLayers? travel)
{
    private WorldPoint? _from, _obstacle;
    private double _heading, _forward;
    private long _after;
    private int _blocked;
    private double? _health;
    public bool Stalled => _blocked >= 3;
    public void Blocked() => _blocked++;

    public void Reset(double? height = null)
    {
        terrain?.Target(true, travel?.CurrentHeight ?? height);
        _from = _obstacle = null;
        _blocked = 0;
        _health = null;
    }

    public void Observe(WorldPoint here, long captured)
    {
        terrain?.Observe(here);
        travel?.TrackGround(here);
        if (_from is not { } from || captured < _after) return;
        _from = null;
        if (from.DistanceTo(here) < .55) _obstacle = Geometry.Offset(from, _heading, 1.6);
        // A successful strafe is useful, but it cannot prove we are getting closer.
        var aim = Geometry.Offset(from, _forward, 1);
        double along = (here.X - from.X) * (aim.X - from.X) + (here.Y - from.Y) * (aim.Y - from.Y);
        _blocked = along >= .55 ? 0 : _blocked + 1;
    }

    public void Health(int fill, int total)
    {
        if (fill <= 0 || total <= 0) return;
        double ratio = (double)fill / total;
        if (_health is { } last && last - ratio < .015 && ratio - last < .15) return;
        _health = ratio;
        _blocked = 0;
        _obstacle = null;
    }

    public void Sent(WorldPoint here, double yaw, CombatMove move, long until)
    {
        if (terrain == null || move.Side != 0 && !move.Detour) return;
        (_from, _forward, _heading, _after) = (here, yaw, yaw + 90 * move.Side, until + 100);
    }

    public string? DodgeSide(CombatArea area, WorldPoint here, double yaw, int? starX, out string reason)
    {
        reason = "";
        string left = "", right = "";
        int preferred = starX < 960 ? -1 : 1;
        foreach (int side in (ReadOnlySpan<int>)[preferred, -preferred])
        {
            var to = Geometry.Offset(here, yaw + 90 * side, 4);
            string block = area.Origin.DistanceTo(to) > area.Radius ? "range" :
                !area.Allows(here, to) ? "fence" : !Clear(here, to) ? "terrain" : "";
            if (block.Length == 0) return side < 0 ? "left" : "right";
            if (side < 0) left = block;
            else right = block;
        }
        reason = $"path.{left}.{right}";
        return null;
    }

    public bool Clear(WorldPoint from, WorldPoint to) => terrain?.CanStep(from, to) ?? true;

    public CombatMove? Plan(CombatArea area, WorldPoint here, double yaw, CombatMove request, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var to = Geometry.Offset(here, yaw + 90 * request.Side, request.Range);
        if (!area.Allows(here, to)) return null;
        if (Clear(here, to) && (_obstacle is not { } block || Geometry.Distance(block, here, to) > .85))
            return request;
        // Never turn a blocked centring tap into a chase.
        if (request.Side != 0 || terrain == null) return null;
        return terrain.Around(area, here, yaw, _obstacle, cancel);
    }
}
