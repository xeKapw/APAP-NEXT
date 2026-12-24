using Apap.Core;

namespace Apap.Games.AzurPromilia;

/// <summary>Local profile annotation. Distances and sorted land/water heights are in scene metres.</summary>
public sealed record FlightBand(double Start, double End, double[] Heights, double Floor, bool Under);

// A route may cross the same cell in two directions at different heights. Keep the
// selected surface on the distance axis, never on the shared terrain or waypoint.
internal sealed class FlightLayers(Func<WorldPoint, WorldPoint> scene, Func<WorldPoint, TerrainColumn> column)
{
    // Distance to a walkable upper surface is only a proxy for headroom.
    internal const double UpperMargin = 12;
    private const double OverMargin = 8;
    // The navigation baker filters tree cylinders taller than 75 scene metres.
    private const double MaxTreeHeight = 75;
    private static bool Surface(Layer l) => l.Kind is 1 or >= 3;
    private sealed class Span(double start, double end, Cell cell, TerrainColumn terrain)
    {
        internal readonly double Start = start, End = end;
        internal readonly Cell Cell = cell;
        internal readonly TerrainColumn Terrain = terrain;
        internal readonly double[] Heights = terrain.Layers switch
        {
            [] => [],
            [var only] => Surface(only) ? [only.Height] : [],
            var all => all.Where(Surface).Select(l => l.Height).Distinct().Order().ToArray()
        };
        internal double? Lower;
        internal double? Over;
        internal double Ceiling;
        internal int Group;
    }
    private readonly List<Span> bands = [];
    private double clearance;

    // Split at exact cell edges. Even a grazing corner must not borrow its neighbour's floor.
    private static double Next(double start, double delta, int cell) => delta == 0 ? double.PositiveInfinity :
        (cell + Math.Sign(delta) * .5 - start) / delta;

    internal void Scan(Waypoint[] points, AtlasInfo atlas, double clearance, double? landing, bool flyOver,
        CancellationToken cancel)
    {
        bands.Clear();
        this.clearance = clearance;
        double distance = 0;
        List<Span> run = [];
        Span? previous = null;
        int group = 0;
        for (int i = 1; i < points.Length; i++)
        {
            var a = points[i - 1].Position;
            var b = points[i].Position;
            var p = scene(a);
            var q = scene(b);
            double length = atlas.DistanceMeters(a, b), dx = q.X - p.X, dz = q.Y - p.Y;
            var cell = Cell.Nearest(p);
            for (double t = 0; t < 1 && length > 0;)
            {
                cancel.ThrowIfCancellationRequested();
                double tx = Next(p.X, dx, cell.X), tz = Next(p.Y, dz, cell.Z);
                double end = Math.Min(1, Math.Min(tx, tz));
                if (end > t)
                {
                    var terrain = column(Geometry.Lerp(a, b, (t + end) / 2));
                    var span = new Span(distance + t * length, distance + end * length, cell, terrain);
                    if (span.Heights.Length > 1)
                    {
                        bands.Add(span);
                        run.Add(span);
                    }
                    else
                    {
                        if (run.Count > 0 && !flyOver)
                            Choose(run, previous, span, landing, clearance, ++group);
                        run.Clear();
                        previous = span;
                    }
                }
                if (tx <= tz) cell = cell with { X = cell.X + Math.Sign(dx) };
                if (tz <= tx) cell = cell with { Z = cell.Z + Math.Sign(dz) };
                t = end;
            }
            distance += length;
        }
        // Without an exit anchor the final stack retains its upper surface.
    }

    private static int Follow(Span from, int level, Span to) =>
        Follow(from.Cell, from.Terrain.Layers[level], level, to.Cell, to.Terrain.Layers);

    internal static int Follow(Cell from, Layer source, int level, Cell to, Layer[] layers)
    {
        if (from == to) return level;
        int dir = Array.IndexOf(Cell.Steps, new Cell(to.X - from.X, to.Z - from.Z));
        if (dir < 0) return -1;
        int next = source.Target(dir);
        if ((uint)next < layers.Length && layers[next].Kind >= 3) return next;
        // Water has no walking edges. Require a measured water surface in adjacent
        // cells at shore level. Never bridge a missing cell or two unlinked land faces.
        return Array.FindIndex(layers, l => (source.Kind == 1 || l.Kind == 1) &&
            Surface(l) && Math.Abs(source.Height - l.Height) <= 1);
    }

    private static void Choose(List<Span> run, Span? entry, Span exit, double? landing, double clearance, int group)
    {
        if (exit.Heights.Length != 1 || exit.Terrain.Wall || entry is { Heights.Length: not 1 } or { Terrain.Wall: true })
            return;
        // Start only from a known single surface or a measured landing on this layer.
        var last = entry ?? run[0];
        bool over = false;
        int level = Array.FindIndex(last.Terrain.Layers, l => Surface(l) &&
            (entry != null || Math.Abs(l.Height - (landing ?? double.PositiveInfinity)) <= 1));
        if (level < 0) return;
        foreach (var span in run)
        {
            level = Follow(last, level, span);
            var t = span.Terrain;
            if (level < 0 || t.Wall || !t.FullRange) return;
            double floor = t.Layers[level].Height;
            // Include non-walkable intermediate surfaces as potential obstructions.
            double ceiling = double.PositiveInfinity;
            foreach (var l in t.Layers)
                if (l.Height > floor) ceiling = Math.Min(ceiling, l.Height);
            if (!double.IsFinite(ceiling) || ceiling - floor < UpperMargin) return;
            if (ceiling - floor < clearance + UpperMargin) over = true;
            span.Ceiling = ceiling;
            last = span;
        }
        if (Follow(last, level, exit) < 0) return;
        // A short bridge near the requested flight height is an obstacle above the
        // continuous ground. Clear its known top instead of adding the whole cruise
        // height a second time. Long roofs keep the normal upper-surface clearance.
        if (over && (run[^1].End - run[0].Start > 48 || clearance < OverMargin ||
            run.Any(s => s.Terrain.FlightTop == null))) return;
        foreach (var span in run)
        {
            span.Group = group;
            span.Lower = span.Heights.Last(z => z < span.Ceiling);
            if (over) span.Over = span.Terrain.FlightTop + OverMargin;
        }
    }

    private int Find(double distance)
    {
        int lo = 0, hi = bands.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (bands[mid].End < distance - 1e-7) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    private double Required(Span b) => b.Lower is not double floor ? b.Heights[^1] :
        b.Over is double high ? Math.Max(floor, high - clearance) : floor;

    internal double Floor(double distance, double top)
    {
        for (int i = Find(distance); i < bands.Count && bands[i].Start <= distance + 1e-7; i++)
            if (bands[i].Heights[^1] == top) return Required(bands[i]);
        return top;
    }

    // Protect both ends of a cell intersection, even when shorter than the terrain sample step.
    internal void Constrain(double start, double length, Action<double, double> include)
    {
        for (int i = Find(start); i < bands.Count && bands[i].Start < start + length; i++)
        {
            var band = bands[i];
            if (band.End <= start) continue;
            double z = Required(band);
            include(Math.Max(0, band.Start - start), z);
            include(Math.Min(length, band.End - start), z);
        }
    }

    internal void UseUpper()
    {
        foreach (var b in bands) b.Lower = null;
    }

    // Check the emitted commands, including both sides of a stationary lift. Each hold is
    // monotone, so the endpoints of its overlap with each cell bound the whole motion.
    internal bool RejectConflicts(Waypoint[] points, AtlasInfo atlas, double origin, CancellationToken cancel)
    {
        if (!bands.Any(b => b.Lower.HasValue)) return false;
        HashSet<int> reject = [];
        double distance = 0, z = origin + Altitude.TakeoffHeight;
        for (int i = 0; i < points.Length; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var p = points[i];
            double seconds = p.AltitudeSeconds;
            double length = i + 1 < points.Length ? atlas.DistanceMeters(p.Position, points[i + 1].Position) : 0;
            double next = z + (p.HoldMeters ?? FlightSpeed.ReferenceMeters(seconds, p.AltitudeMode));
            double At(double d) => p.AltitudeMode != AltitudeMode.Smooth || d >= distance + length ? next :
                z + FlightSpeed.ReferenceMeters(Math.CopySign(Math.Clamp((d - distance) / FlightSpeed.ForwardAtReference,
                    0, Math.Abs(seconds)), seconds), AltitudeMode.Smooth);
            for (int j = Find(distance); j < bands.Count && bands[j].Start <= distance + length + 1e-7; j++)
            {
                var b = bands[j];
                if (b.Lower is not double floor) continue;
                double a = b.Start <= distance + 1e-7 ? z : At(b.Start);
                double end = At(b.End);
                double high = Math.Max(a, end), low = Math.Min(a, end);
                if (b.Over is double over ? low < over - 1e-5 :
                    high > b.Ceiling - UpperMargin + 1e-5 || low < floor - 1e-5 ||
                    b.Terrain.TreeTop is float tree && tree >= low - 2 && tree - MaxTreeHeight <= high + UpperMargin ||
                    b.Terrain.Obstacle is float top && top >= low - 2 && top < b.Ceiling - 2)
                    reject.Add(b.Group);
            }
            distance += length;
            z = next;
        }
        if (reject.Count == 0) return false;
        foreach (var b in bands)
            if (reject.Contains(b.Group)) b.Lower = null;
        return true;
    }

    internal FlightBand[] Export() => bands.Select(b =>
        new FlightBand(b.Start, b.End, b.Heights, b.Lower ?? b.Heights[^1], b.Lower.HasValue && !b.Over.HasValue)).ToArray();
}
