using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

internal sealed class FlightTerrain(AtlasInfo atlas, NavMeshPack mesh, LayerGrid grid,
    KiboSite[]? teleports = null, KiboSite[]? bossStarts = null)
{
    private readonly PinSurface _pins = PinSurface.For(atlas.Id, teleports);
    internal double UnitsPerMeter => atlas.UnitsPerMeter;
    internal WorldPoint World(double x, double z) => mesh.SceneToWorld(atlas, new(x, z));
    internal WorldPoint SceneAt(WorldPoint p) => mesh.WorldToScene(atlas, p);
    internal double Distance(WorldPoint a, WorldPoint b) => SceneAt(a).DistanceTo(SceneAt(b));

    internal (double Stop, double Moving)? Uphill(WorldPoint from, WorldPoint to, double start)
    {
        if (!CanAdjust(from, start, start + 1)) return null;
        var a = SceneAt(from);
        var b = SceneAt(to);
        double length = a.DistanceTo(b);
        return FlightClearance.Uphill(start, length, (t, side) =>
        {
            var p = Geometry.Lerp(a, b, t);
            var sample = World(p.X - side * (b.Y - a.Y) / length, p.Y + side * (b.X - a.X) / length);
            return mesh.TerrainAt(atlas, sample, grid);
        });
    }

    internal WorldPoint[]? Bypass(WorldPoint from, WorldPoint to, double altitude, FlightBlock? block)
    {
        var start = CellAt(from);
        var end = CellAt(to);
        double distance = start.Distance(end);
        if (distance < 4) return null;
        // Missing surfaces never trigger an evasive manoeuvre, nor can a new path cross them.
        bool knownBlock = false;
        int span = Math.Min(24, (int)distance);
        for (int i = 1; i <= span; i++)
        {
            var p = CellAt(Geometry.Lerp(from, to, i / distance));
            var t = mesh.TerrainAt(atlas, World(p.X, p.Z), grid);
            if (block?.Covers(p) == true || t.BlocksCruise(altitude)) { knownBlock = true; break; }
        }
        if (!knownBlock) return null;
        var path = FlightClearance.Preview(start, end, altitude,
            c => FlightClearance.Top(atlas, mesh, grid, c), levelOnly: true, block: block);
        if (path == null) return null;
        List<WorldPoint> line = [from];
        // Follow the farthest visible bend. Check the actual fractional endpoints too.
        WorldPoint Point(int i) => i == path.Count - 1 && path[i].Point == end
            ? to : World(path[i].Point.X, path[i].Point.Z);
        for (int i = 0; i < path.Count - 1;)
        {
            int next = path.Count - 1;
            while (next > i && !ClearChord(line[^1], Point(next), altitude, block: block)) next--;
            if (next == i || i == 0 && next == path.Count - 1) return null;
            line.Add(Point(next));
            i = next;
        }
        if (path[^1].Point != end) line.Add(to);
        return line.ToArray();
    }

    internal bool ClearChord(WorldPoint a, WorldPoint b, double altitude, bool includeNeighbors = true, FlightBlock? block = null)
    {
        double ceiling = altitude - FlightClearance.Margin(block);
        int count = Math.Max(1, (int)Math.Ceiling(Distance(a, b) * 2));
        Cell? last = null;
        for (int i = 0; i <= count; i++)
        {
            var p = Geometry.Lerp(a, b, i / (double)count);
            if (!(mesh.TerrainAt(atlas, p, grid).FlightTop <= ceiling)) return false;
            // An authored leg follows its existing line. A new bypass also needs room for bends.
            if (!includeNeighbors) continue;
            var cell = CellAt(p);
            if (last == cell) continue;
            last = cell;
            if (!ClearAround(cell, ceiling, block)) return false;
        }
        return true;
    }

    private bool ClearAround(Cell cell, double ceiling, FlightBlock? block)
    {
        for (int x = -1; x <= 1; x++)
        for (int y = -1; y <= 1; y++)
        {
            var neighbor = cell + new Cell(x, y);
            if (block?.Covers(neighbor) == true || !(FlightClearance.Top(atlas, mesh, grid, neighbor) <= ceiling))
                return false;
        }
        return true;
    }

    internal double? LandingDelta(WorldPoint here, double z)
    {
        if (Floor(here) is not double floor || z - floor <= 14) return null;
        double goal = floor + 8;
        return CanAdjust(here, z, goal) && ClearAround(CellAt(here), goal - 6, null) ? goal - z : null;
    }

    internal Cell CellAt(WorldPoint p)
    {
        var s = SceneAt(p);
        return Cell.Nearest(s);
    }

    internal double? Floor(WorldPoint p) => grid.At(CellAt(p)) is [{ } first, ..] ? first.Height : null;

    internal double? DepartureOrigin(Waypoint first)
    {
        if (first.Teleport is { } pin)
        {
            bool boss = !string.IsNullOrWhiteSpace(first.BossName);
            var sites = boss ? bossStarts : teleports;
            var site = sites?.FirstOrDefault(s => (!boss || s.Label == first.BossName) &&
                pin.DistanceTo(new(s.X * atlas.MetersPerPixel, s.Y * atlas.MetersPerPixel)) <= 1);
            if (site is { Landing: { } pad, LandingAltitude: double z } && double.IsFinite(z))
            {
                var at = new WorldPoint(pad.X * atlas.MetersPerPixel, pad.Y * atlas.MetersPerPixel);
                if (!boss && at.DistanceTo(first.Position) < 2) return Origin(first.Position, z);
                // A stale boss entry must not discard an unambiguous ground origin.
                if (boss && atlas.DistanceMeters(at, first.Position) < 2 &&
                    grid.At(CellAt(first.Position)).Any(l => l.Kind >= 3 && Math.Abs(l.Height - z) <= 2))
                    return z;
            }
        }
        return Origin(first.Position, null);
    }

    internal double? Origin(WorldPoint p, double? marker)
    {
        var cell = CellAt(p);
        if (marker is { } z)
            return grid.At(cell).Any(l => Math.Abs(l.Height - z) <= 2) ? z : null;
        return grid.At(cell) is [{ Kind: >= 3 } floor] ? floor.Height : null;
    }

    internal bool SeekingPad(WorldPoint obstacle, WorldPoint here, double altitude)
    {
        var d = Distance(obstacle, here);
        return d < 12 || d < 35 && (!CanAdjust(here, altitude + 1, altitude) || !PinCandidates(here, altitude).Any());
    }

    internal bool CanAdjust(WorldPoint p, double from, double to)
    {
        var sample = mesh.TerrainAt(atlas, p, grid);
        if (!double.IsFinite(from + to) || sample.Layers is not [.., { } surface] ||
            sample.Layers.Length > 1 && sample.LaunchLayer() is not { Kind: 1 } ||
            (!sample.FullRange && sample.Obstacle == null) || sample.FlightTop is not double top) return false;
        if (from < surface.Height - 1 || to < surface.Height + 3) return false;
        // On a verified pad the ground model includes the landing surface itself.
        return top <= Math.Min(from, to) - 2 || to >= from && Landing(CellAt(p)) != null;
    }

    internal bool Walk(WorldPoint from, WorldPoint to)
    {
        var a = CellAt(from);
        var b = CellAt(to);
        List<Node> steps = [];
        if (grid.At(a).Length != 1 || grid.At(b).Length != 1 ||
            grid.Trace(new(a, 0), b, steps) is not { Level: 0 } ||
            steps.Any(step => grid.At(step.Point).Length != 1)) return false;
        return mesh.SegmentWalkable(atlas, from, to);
    }

    // Start at the interrupted flight position. Only that end can anchor a lower passage.
    internal bool Approach(WorldPoint from, WorldPoint to, double height, double? measured = null)
    {
        int count = Math.Max(1, (int)Math.Ceiling(Distance(from, to) * 2));
        var clearance = new ReturnClearance(Math.Min(height, measured ?? height), Math.Max(height, measured ?? height));
        for (int i = 0; i <= count; i++)
        {
            var p = Geometry.Lerp(to, from, (double)i / count);
            if (!clearance.Accept(CellAt(p), mesh.TerrainAt(atlas, p, grid))) return false;
        }
        return true;
    }

    // Screen only the footprint. Neither the approach nor the sky is certified clear.
    internal record Pad(int X, int Z, double Height, double Spread, bool Water = false);
    internal Pad? Landing(Cell center) => Footprint(center, false);
    internal Pad? PinAt(Cell center) => Footprint(center, true);

    private Pad? Footprint(Cell center, bool pin)
    {
        int min = int.MaxValue, max = int.MinValue;
        double height = 0;
        bool? water = null;
        for (int z = -2; z <= 2; z++)
            for (int x = -2; x <= 2; x++)
            {
                var p = center + new Cell(x, z);
                var w = World(p.X, p.Z);
                var sample = mesh.TerrainAt(atlas, w, grid);
                if ((pin ? _pins.At(sample) : sample.LaunchLayer()) is not { } l) return null;
                water ??= l.Kind == 1;
                if (water != (l.Kind == 1)) return null;
                if (p == center) height = l.Height;
                min = Math.Min(min, l.Dm); max = Math.Max(max, l.Dm);
                if (max - min > (water.Value ? 2 : 6)) return null;
            }
        return new(center.X, center.Z, height, (max - min) / 10d, water == true);
    }

    // Opening the map usually centres the player, but a panned or edge-clamped map may not.
    // The HUD fix is measured before opening. The large-map arrow can be obscured by the pin itself.
    internal Pixel PinPixel(MapFix map, Pixel center, WorldPoint candidate, bool inPlace) =>
        inPlace && Distance(map.Unproject(center), candidate) <= 1 ? center : map.Project(candidate);

    internal bool SamePin(MapFix? map, Pixel picked, WorldPoint pin, out double? offset)
    {
        offset = map == null ? null : Distance(map.Unproject(picked), pin);
        return map is { Inliers: >= 10 } && offset is <= 2;
    }

    internal IEnumerable<(WorldPoint Point, Pad Pad, bool InPlace)> PinCandidates(WorldPoint player, double? desired,
        bool initial = false)
    {
        if (Floor(player) is not { } floor) yield break;
        // A high flag has two possible solutions. Use the plan only to order sites,
        // never to choose the sign of a measured height difference.
        bool Raised(double height) => height > floor + 3 &&
            (desired is not double z || 2 * height - z >= floor - 1);
        var direct = PinAt(CellAt(player));
        if (direct != null && !Raised(direct.Height)) yield return (player, direct, true);
        var s = SceneAt(player);
        // Rank before spacing and truncation so a roof cannot crowd out a
        // lower reference at the far side of the search area.
        bool Defer(Cell p) => _pins.Level(grid.At(p)) is not { } l || Raised(l.Height);
        // Without a datum, skip overhead surfaces before testing their full footprint.
        var nearby = initial
            ? Nearby(s.X, s.Y, 24, 6, p => Defer(p) ? null : PinAt(p))
            : Nearby(s.X, s.Y, 24, 6, PinAt, Defer);
        foreach (var pad in nearby.Where(p => !Raised(p.Height)).OrderBy(p => p.Height > floor - 8))
            yield return (World(pad.X, pad.Z), pad, false);
        if (initial) yield break;
        if (direct != null && Raised(direct.Height)) yield return (player, direct, true);
        foreach (var pad in nearby.Where(p => Raised(p.Height)))
            yield return (World(pad.X, pad.Z), pad, false);
    }

    internal List<Pad> Candidates(double x, double z, int limit = 3, double minimum = 0) =>
        Nearby(x, z, limit, minimum, Landing);

    private static List<Pad> Nearby(double x, double z, int limit, double minimum, Func<Cell, Pad?> select,
        Func<Cell, bool>? defer = null)
    {
        List<Pad> result = [];
        double Distance(Cell c) => Math.Pow(x - c.X, 2) + Math.Pow(z - c.Z, 2);
        var nearby = from i in Enumerable.Range((int)Math.Round(x) - 35, 71)
                     from j in Enumerable.Range((int)Math.Round(z) - 35, 71)
                     let p = new Cell(i, j)
                     where Distance(p) <= 35 * 35 && Distance(p) >= minimum * minimum
                     orderby defer?.Invoke(p) == true, Distance(p)
                     select p;
        foreach (var p in nearby)
        {
            if (result.Any(a => p.Distance(new(a.X, a.Z)) < 6)) continue;
            if (select(p) is { } pad) result.Add(pad);
            if (result.Count >= limit) break;
        }
        return result;
    }
}
