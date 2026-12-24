using Apap.Core;

namespace Apap.Games.AzurPromilia;

public static partial class FlightPlanner
{
    // Some teleport landings are underneath a platform or a large non-walkable canopy.
    public static bool CoveredLaunch(AtlasInfo atlas, NavMeshPack mesh, WorldPoint point, double landing)
    {
        if (mesh.MapId != atlas.Id || mesh.Layers is not { } grid || !grid.Matches(atlas)) return false;
        var t = mesh.TerrainAt(atlas, point, grid);
        double above = landing + FlightSpeed.GroundRise;
        return t.Wall || t.TreeTop > above || t.Obstacle > above || t.Ground > above ||
            t.Layers.Any(l => l.Height > above);
    }

    // Replace a surveyed altitude only when the whole flight fits above a known corridor.
    // A walkable island does not give us the shape of its underside.
    public static (double Height, WorldPoint? Bend) LevelCruise(AtlasInfo atlas, NavMeshPack mesh,
        WorldPoint start, WorldPoint end, double minimum, double fallback, bool surveyed)
    {
        if (mesh.MapId != atlas.Id || mesh.Layers is not { } grid || !grid.Matches(atlas) ||
            surveyed && fallback <= minimum || !atlas.Contains(start) || !atlas.Contains(end)) return (fallback, null);
        var a = mesh.WorldToScene(atlas, start);
        var b = mesh.WorldToScene(atlas, end);
        double length = a.DistanceTo(b);
        if (length < 1 || length > 4096) return (fallback, null);

        double? Peak(Cell cell)
        {
            var p = mesh.SceneToWorld(atlas, new(cell.X, cell.Z));
            var t = mesh.TerrainAt(atlas, p, grid);
            if (t.Wall || !t.FullRange) return null;
            if (t.FlightTop is double top) return top;
            // Cliffs can have obstacle samples without a walkable floor.
            if (t.Obstacle is not float rock) return null;
            double z = Math.Max(rock, t.TreeTop ?? rock);
            foreach (var layer in t.Layers) z = Math.Max(z, layer.Height);
            return z;
        }

        var result = LowerCruise(a, b, minimum, fallback, Peak, surveyed);
        return (result.Height, result.Bend is { } via ? mesh.SceneToWorld(atlas, via) : null);
    }

    internal static (double Height, WorldPoint? Bend) LowerCruise(WorldPoint a, WorldPoint b,
        double minimum, double fallback, Func<Cell, double?> peak, bool surveyed = true)
    {
        const double margin = 12;
        double length = a.DistanceTo(b);
        var direct = LevelPeak(a, b, peak, double.PositiveInfinity);
        // A new path has no surveyed height to fall back on above a tall tree.
        double best = fallback;
        if (direct is { } d)
        {
            double clear = Math.Max(minimum, Math.Ceiling(d.Top + margin));
            best = surveyed ? Math.Min(fallback, clear) : clear;
        }
        if (length < 80 || best - minimum < 30) return (best, null);

        // Try a single gentle pass on either side of the tallest obstruction. Keep the straight
        // route unless the two shorter vertical holds pay for the turn by at least five seconds.
        double position = Math.Clamp(direct?.Position ?? .5, .35, .65);
        var pivot = Geometry.Lerp(a, b, position);
        double offset = Math.Min(48, length * .12);
        double heading = Geometry.Bearing(a, b);
        WorldPoint? bend = null;
        double height = best, saving = 5;
        foreach (int sign in new[] { -1, 1 })
        {
            var via = Geometry.Offset(pivot, heading + sign * 90, offset);
            if (!Route.GentleBend(a, via, b)) continue;
            double extra = (a.DistanceTo(via) + via.DistanceTo(b) - length) / Forward;
            double limit = best - margin - FlightSpeed.ReferenceMeters((saving + extra) / 2, AltitudeMode.Stop);
            if (LevelPeak(a, via, peak, limit) is not { } first ||
                LevelPeak(via, b, peak, limit) is not { } second) continue;
            double z = Math.Max(minimum, Math.Ceiling(Math.Max(first.Top, second.Top) + margin));
            double gain = 2 * FlightSpeed.ReferenceSeconds(best - z) - extra;
            if (gain > saving) (height, bend, saving) = (z, via, gain);
        }
        return (height, bend);
    }

    // Scan each metre cell in a capsule, including both end caps. Allow six metres for
    // steering drift and another 1.5 for the coarser obstacle raster at the edges.
    private static (double Top, double Position)? LevelPeak(WorldPoint a, WorldPoint b,
        Func<Cell, double?> peak, double limit)
    {
        const double radius = 7.5;
        bool swap = Math.Abs(b.Y - a.Y) > Math.Abs(b.X - a.X);
        if (swap) (a, b) = (new(a.Y, a.X), new(b.Y, b.X));
        double dx = b.X - a.X, dy = b.Y - a.Y, size = dx * dx + dy * dy;
        double top = double.NegativeInfinity, position = 0;
        int start = (int)Math.Ceiling(Math.Min(a.X, b.X) - radius);
        int end = (int)Math.Floor(Math.Max(a.X, b.X) + radius);
        for (int x = start; x <= end; x++)
        {
            double y0 = a.Y + dy * Math.Clamp((x - a.X) / dx, 0, 1);
            // On the dominant axis the perpendicular strip spans at most radius * sqrt(2).
            for (int y = (int)Math.Ceiling(y0 - 11); y <= y0 + 11; y++)
            {
                double t = Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / size, 0, 1);
                double u = x - a.X - dx * t, v = y - a.Y - dy * t;
                if (u * u + v * v > radius * radius) continue;
                if (peak(swap ? new(y, x) : new(x, y)) is not double z || z >= limit) return null;
                if (z > top) (top, position) = (z, t);
            }
        }
        return (top, position);
    }
}
