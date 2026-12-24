using Apap.Core;

namespace Apap.Games.AzurPromilia;

internal readonly record struct TerrainColumn(Layer[] Layers, float? Ground, float? Obstacle, float? TreeTop, bool Wall, bool FullRange = false)
{
    // The baked obstacle raster clips at ground + 35 m. Beyond that the roof is unknown.
    internal bool Clipped => !FullRange && Obstacle - Ground >= 34.97;

    // A submerged bed does not prevent takeoff. A roof does, even if markers
    // pass through it. Water has no walking links and must be the top surface.
    internal Layer? LaunchLayer()
    {
        if (TreeTop != null || !FullRange && Obstacle == null || Ground is not float ground ||
            FlightTop is not double top) return null;
        Layer? surface = Layers switch
        {
            [{ Kind: >= 3, Links: 0x11111111 } land] => land,
            [.., { Kind: 1 } water] => water,
            _ => null
        };
        return surface is { } l && Math.Abs(ground - l.Height) <= 1 && top - l.Height <= 2 ? l : null;
    }

    // A column maximum is a conservative bound for new paths, not a solid pillar.
    internal bool BlocksCruise(double z)
    {
        if (Wall) return true;
        if (Ground == null || Clipped || !double.IsFinite(z)) return false;
        if (TreeTop >= z) return true;
        bool lower = false;
        foreach (var layer in Layers)
        {
            if (Math.Abs(layer.Height - z) <= 1) return true;
            if (layer.Height < z - 1) lower = true;
        }
        // No underside geometry. Leave ambiguous overhangs to the progress watchdog.
        if (lower && Obstacle > z + 2) return false;
        return Obstacle >= z && (Ground >= z - 1 || Obstacle <= z + 2);
    }

    internal double? FlightTop
    {
        get
        {
            if (Wall || Ground is not float ground || Clipped) return null;
            double top = Math.Max(ground, Math.Max(Obstacle ?? ground, TreeTop ?? ground));
            foreach (var layer in Layers) top = Math.Max(top, layer.Height);
            return top;
        }
    }
}

public sealed partial class NavMeshPack
{
    private float[]? _flightTops = null;
    internal TerrainColumn TerrainAt(AtlasInfo atlas, WorldPoint world, LayerGrid grid)
    {
        if (MapId != atlas.Id || !TryWorldToCell(atlas, world, out int r, out int c))
            return new([], null, null, null, false);
        int i = r * GridWidth + c;
        var layers = grid.At(Cell.Nearest(WorldToScene(atlas, world)));
        float? floor = TryCellGroundHeight(r, c, out var ground) ? ground : null;
        if (_flightTops != null && floor == null && layers is [{ Kind: >= 3 } l]) floor = (float)l.Height;
        float? obstacle = _flightTops != null
            ? float.IsFinite(_flightTops[i]) ? _flightTops[i] : null
            : _obsQ16[i] == InvalidQ16 ? null : ObsMin + _obsQ16[i] * ObsStep;
        return new(layers, floor, obstacle,
            _treeTops.TryGetValue(i, out var tree) ? tree : null, (_flags[i] & FlagAirWall) != 0, _flightTops != null);
    }
}

// Only a measured stall on the current leg creates this exclusion. Keep its
// near edge ahead of the stopped mount so a horizontal way out remains possible.
internal readonly record struct FlightBlock(Cell Center, int Radius)
{
    internal static FlightBlock? Ahead(Cell start, Cell aim, int attempt)
    {
        double length = start.Distance(aim);
        int radius = attempt > 1 ? 6 : 4;
        if (length < 2 * radius + 5) return null;
        double t = (radius + 3) / length;
        return new(new(start.X + (int)Math.Round((aim.X - start.X) * t),
            start.Z + (int)Math.Round((aim.Z - start.Z) * t)), radius);
    }

    internal bool Covers(Cell cell) => cell.Distance(Center) <= Radius;
}

// A walkable surface tells us nothing about the clearance underneath it.
internal static class FlightClearance
{
    internal static double? Top(AtlasInfo atlas, NavMeshPack mesh, LayerGrid grid, Cell cell) =>
        mesh.TerrainAt(atlas, mesh.SceneToWorld(atlas, new(cell.X, cell.Z)), grid).FlightTop;

    internal readonly record struct Step(Cell Point, int Rise);

    // A plain transfer to higher ground has no authored vertical budget. Scan
    // once before leaving. Use the baked collision top across steep, unwalkable
    // slopes. An air wall or ambiguous floor cannot be solved by climbing.
    internal static (double Stop, double Moving)? Uphill(double start, double distance,
        Func<double, int, TerrainColumn> sample)
    {
        if (!double.IsFinite(start + distance) || distance is < 8 or > 1280 ||
            sample(1, 0).Layers is not [{ } end] || end.Height < start + 3) return null;
        int count = (int)Math.Ceiling(distance * 2);
        double rise = 0, stop = 0;
        for (int i = 0; i <= count; i++)
        for (int side = -1; side <= 1; side++)
        {
            double t = (double)i / count;
            var column = sample(t, side);
            if (column.Layers.Length > 1) return null;
            if (column is { Ground: null, FullRange: true, Obstacle: float solid })
                column = column with { Ground = solid };
            if (column.FlightTop is not double height || !double.IsFinite(height) || height > end.Height + 35) return null;
            double required = height + 6 - start;
            rise = Math.Max(rise, required);
            // Leave six metres for starting W and reserve about half the
            // horizontal run for steering and acceleration during a moving lift.
            stop = Math.Max(stop, required - Math.Max(0, distance * t - 6) * .5);
        }
        return rise - stop < 2 ? (rise, 0) : (stop, rise - stop);
    }

    // A flat mixed takeoff clears 5.7 m. Only relax the margin on a measured
    // blockage, keeping the same neighbour checks and rejecting unknown cells.
    internal static double Margin(FlightBlock? block) => block.HasValue ? 4.5 : 6;

    // Each edge moves one scene metre, so thin walls cannot be skipped.
    internal static List<Step>? Preview(Cell start, Cell end, double altitude, Func<Cell, double?> surface,
        bool levelOnly = false, FlightBlock? block = null)
    {
        double distance = start.Distance(end);
        if (!double.IsFinite(altitude) || distance < 4) return null;
        double fraction = Math.Min(1, 24 / distance);
        Cell Along(double t) => new((int)Math.Round(start.X + (end.X - start.X) * fraction * t),
                                    (int)Math.Round(start.Z + (end.Z - start.Z) * fraction * t));
        var goal = Along(1);
        var cache = new Dictionary<Cell, double>();
        double Floor(Cell p)
        {
            if (!cache.TryGetValue(p, out double z))
                cache[p] = z = block?.Covers(p) == true ? double.PositiveInfinity : surface(p) ?? double.PositiveInfinity;
            return z;
        }
        bool Safe(Step s)
        {
            for (int x = -1; x <= 1; x++)
                for (int z = -1; z <= 1; z++)
                    if (!(Floor(s.Point + new Cell(x, z)) + Margin(block) <= altitude + s.Rise)) return false;
            return true;
        }
        Step origin = new(start, 0);
        if (!Safe(origin) || !Enumerable.Range(1, 48).Any(i => !Safe(new(Along(i / 48d), 0)))) return null;
        var open = new PriorityQueue<Step, int>();
        var cost = new Dictionary<Step, int> { [origin] = 0 };
        var parent = new Dictionary<Step, Step>();
        open.Enqueue(origin, 0);
        for (int n = 0; n < 4096 && open.TryDequeue(out var p, out _); n++)
        {
            if (p.Point == goal && p.Rise == 0)
            {
                List<Step> path = [p];
                while (parent.TryGetValue(p, out var previous)) path.Add(p = previous);
                path.Reverse();
                return path;
            }
            for (int i = 0; i < (levelOnly ? 4 : 6); i++)
            {
                Step next = i < 4 ? new(p.Point + Cell.Steps[i], p.Rise) : new(p.Point, p.Rise + (i == 4 ? 1 : -1));
                int g = cost[p] + (i < 4 ? 1 : 2);
                if (next.Rise is < 0 or > 12 || g > 56 || cost.TryGetValue(next, out int old) && old <= g ||
                    !Safe(next)) continue;
                cost[next] = g;
                parent[next] = p;
                open.Enqueue(next, g + Math.Abs(next.Point.X - goal.X) + Math.Abs(next.Point.Z - goal.Z) + 2 * next.Rise);
            }
        }
        return null;
    }
}
