using Apap.Core;

namespace Apap.Games.AzurPromilia;

// A larger value means more terrain on screen. Keep hints local to this process.
internal sealed class MapZoomHints
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Map, string Node), double> _limits = new();

    internal static double Scale(double metersPerPixel, int height) => metersPerPixel * height / 1080d;

    internal void Confirm(string map, string node, double failed, double landed)
    {
        if (!(landed > 0 && double.IsFinite(landed))) return;
        var key = (map, node);
        if (double.IsFinite(failed) && failed > landed * 1.05)
            _limits[key] = failed;
        else if (ShouldEnlarge(map, node, landed))
            _limits.TryRemove(key, out _);
    }

    internal bool ShouldEnlarge(string map, string node, double scale) =>
        double.IsFinite(scale) && _limits.TryGetValue((map, node), out double limit) && scale >= limit * .99;
}

/// <summary>Metres east and south from the top left of the atlas. Bearings clockwise from north.</summary>
public static class Geometry
{
    public static int BrakeTapMs(bool flying, bool mounted) => flying ? 120 : mounted ? 55 : 0;

    public static WorldPoint Lerp(WorldPoint a, WorldPoint b, double t) =>
        new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

    public static double Bearing(WorldPoint a, WorldPoint b) =>
        (Math.Atan2(b.X - a.X, a.Y - b.Y) * 180 / Math.PI + 360) % 360;

    public static double Turn(double from, double to) => Math.IEEERemainder(to - from, 360);

    internal const int MaxTurnPixels = 460;
    public static int TurnPixels(double yaw, double pixelsPerDegree) =>
        (int)Math.CopySign(Math.Clamp(Math.Abs(yaw * pixelsPerDegree), 1, MaxTurnPixels), yaw);

    // Half of the arrival radius is reserved for position quantization and motion after key-up.
    public static bool InCorridor(double distance, double yawDeg, double radius) =>
        Math.Abs(yawDeg) < 25 && Math.Abs(Math.Sin(yawDeg * Math.PI / 180)) * distance <= radius * .5;

    public static WorldPoint Offset(WorldPoint a, double headingDeg, double distance)
    {
        double angle = headingDeg * Math.PI / 180;
        return new(a.X + distance * Math.Sin(angle), a.Y - distance * Math.Cos(angle));
    }

    // Only a hint after other recovery evidence. Never reject a valid map on scale alone.
    internal static bool TryUndoZoom(string reason, double before, double after) =>
        reason is "selection" or "marker" or "knownScale" ||
        reason == "stalled" && before > 0 && double.IsFinite(after / before) && after / before >= 1.6;

    // An opening map or a pan can temporarily leave no usable registration for the pin.
    public static bool RetryRegistration(bool hasPin, int misses, long elapsedMs) =>
        misses < 2 || hasPin && elapsedMs < 1500;

    // A delayed OCR result must not turn a pre-loading frame into a fresh retry.
    internal static bool AwaitTeleport(long clicked, long captured) => captured - clicked < 3000;

    internal static double PulseSeconds(bool walking, double distance, double toAim, bool final, double radius, double speed)
    {
        // The destination tolerance does not apply to an intermediate bend.
        double advance = walking ? toAim - (final ? radius * .4 : 0) : Math.Min(distance, toAim) - radius * .4;
        return Math.Clamp(advance / Math.Max(.5, speed), walking ? .10 : .5, 1.5);
    }

    public static bool Settled(Pixel before, Pixel current, int height)
    {
        double tolerance = Math.Max(2, height / 270d);
        return Math.Abs((long)current.X - before.X) <= tolerance && Math.Abs((long)current.Y - before.Y) <= tolerance;
    }

    // Retry around the latest projection. A pan or zoom never consumes a click attempt.
    public static Pixel? MapSelection(Pixel target, PixelRect safe, int height, int attempt)
    {
        if (!safe.Contains(target)) return null;
        if (attempt == 0) return target;
        int step = Math.Max(1, (int)Math.Round(14 * height / 1080d));
        int direction = target.X < safe.Center.X ? 1 : -1;
        var first = target with { X = target.X + direction * step };
        var second = target with { X = target.X - direction * step };
        if (!safe.Contains(second))
            second = target with { Y = target.Y + (target.Y < safe.Center.Y ? step : -step) };
        return attempt switch
        {
            1 when safe.Contains(first) => first,
            2 when safe.Contains(second) => second,
            _ => null
        };
    }

    public static (Pixel Start, Pixel End) MapPan(PixelRect safe, Pixel target, int retry = 0)
    {
        // Keep both ends well inside the viewport, even for a multi-screen journey.
        var center = safe.Center;
        int dx = Math.Clamp(center.X - target.X, -safe.Width * 2 / 3, safe.Width * 2 / 3);
        int dy = Math.Clamp(center.Y - target.Y, -safe.Height * 2 / 3, safe.Height * 2 / 3);
        var from = new Pixel(center.X - dx / 2, center.Y - dy / 2);
        // A quest pin can eat a drag. Retry on an adjacent strip without changing the vector.
        int offset = retry switch { 1 => -1, 2 => 1, _ => 0 };
        int x = offset * (safe.Width - Math.Abs(dx)) / 4;
        int y = offset * (safe.Height - Math.Abs(dy)) / 4;
        from = new Pixel(from.X + x, from.Y + y);
        return (from, new(from.X + dx, from.Y + dy));
    }

    public static double Project(WorldPoint p, WorldPoint a, WorldPoint b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double size = dx * dx + dy * dy;
        return size <= 1e-12 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / size, 0, 1);
    }

    public static double Distance(WorldPoint p, WorldPoint a, WorldPoint b) =>
        p.DistanceTo(Lerp(a, b, Project(p, a, b)));

    public static double Length(ReadOnlySpan<WorldPoint> path)
    {
        double length = 0;
        for (int i = 1; i < path.Length; ++i) length += path[i - 1].DistanceTo(path[i]);
        return length;
    }

    private static double Cross(WorldPoint a, WorldPoint b, WorldPoint p) =>
        (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);

    public static bool Intersects(WorldPoint a, WorldPoint b, WorldPoint c, WorldPoint d)
    {
        if (Math.Max(a.X, b.X) < Math.Min(c.X, d.X) || Math.Min(a.X, b.X) > Math.Max(c.X, d.X) ||
            Math.Max(a.Y, b.Y) < Math.Min(c.Y, d.Y) || Math.Min(a.Y, b.Y) > Math.Max(c.Y, d.Y)) return false;
        return Cross(a, b, c) * Cross(a, b, d) <= 0 && Cross(c, d, a) * Cross(c, d, b) <= 0;
    }

    public static bool Crosses(WorldPoint a, WorldPoint b, ReadOnlySpan<WorldPoint> polygon)
    {
        if (polygon.Length < 3) return false;
        var previous = polygon[^1];
        foreach (var p in polygon)
        {
            if (Intersects(a, b, previous, p)) return true;
            previous = p;
        }
        return false;
    }

    // A concave zone may intersect the same ray several times. Check each open
    // interval, including when the measured start lies exactly on a vertex.
    internal static bool LeavesOnly(WorldPoint a, WorldPoint b, ReadOnlySpan<WorldPoint> polygon)
    {
        if (!Inside(a, polygon)) return false;
        List<double> cuts = [0, 1];
        var prev = polygon[^1];
        foreach (var p in polygon)
        {
            if (Intersects(a, b, prev, p))
            {
                double x = Cross(prev, p, a), y = Cross(prev, p, b);
                if (x != y) cuts.Add(x / (x - y));
                else
                {
                    cuts.Add(Project(prev, a, b));
                    cuts.Add(Project(p, a, b));
                }
            }
            prev = p;
        }
        cuts.Sort();
        bool left = false;
        for (int i = 1; i < cuts.Count; i++)
        {
            if (cuts[i] - cuts[i - 1] <= 1e-9) continue;
            if (!Inside(Lerp(a, b, (cuts[i - 1] + cuts[i]) / 2), polygon)) left = true;
            else if (left) return false;
        }
        return !left || !Inside(b, polygon);
    }

    public static bool Inside(WorldPoint p, ReadOnlySpan<WorldPoint> polygon)
    {
        bool inside = false;
        if (polygon.Length < 3) return false;
        var a = polygon[^1];
        foreach (var b in polygon)
        {
            if (Distance(p, a, b) <= 1e-7) return true;
            if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X)
                inside = !inside;
            a = b;
        }
        return inside;
    }

    public static bool Crossed(WorldPoint? previous, WorldPoint current, WorldPoint goal, double radius,
        double maxPlausibleStep) =>
        current.DistanceTo(goal) <= radius ||
        (previous is { } p && p.DistanceTo(current) <= maxPlausibleStep && Distance(goal, p, current) <= radius);
}

/// <summary>Only the current segment and its contiguous outgoing neighbour are eligible at a crossing.</summary>
public sealed class PathCursor(WorldPoint[] path)
{
    public WorldPoint[] Path { get; } = path;
    public int Segment { get; private set; }
    public double Deviation { get; private set; }
    public WorldPoint Foot { get; private set; }

    // Following a fence around a bend may temporarily increase straight-line distance.
    internal double Remaining(WorldPoint p) =>
        p.DistanceTo(Path[Segment + 1]) + Geometry.Length(Path.AsSpan(Segment + 1));

    public WorldPoint Aim(WorldPoint p, double lookAhead, double forwardReach,
        Func<WorldPoint, WorldPoint, bool>? canAdvance = null)
    {
        if (Path.Length < 2) return Path.Length == 0 ? p : Path[0];
        double reach = Math.Max(0, forwardReach);
        while (Segment + 2 < Path.Length)
        {
            var end = Path[Segment + 1];
            double remaining = end.DistanceTo(p);
            // A delayed position sample can already be on the outgoing leg. Only
            // follow that adjacent leg if its endpoint is reachable on the same layer.
            if (canAdvance != null && remaining > 1.2 && remaining <= Math.Max(4, reach + 1.2))
            {
                var outgoing = Path[Segment + 2];
                double offset = Geometry.Distance(p, end, outgoing);
                if (offset <= 1.2 && offset + .5 < Geometry.Distance(p, Path[Segment], end) &&
                    canAdvance(p, outgoing))
                {
                    Segment++;
                    break;
                }
            }
            if (remaining > reach + 1.2) break;
            double t = Geometry.Project(p, Path[Segment], end);
            double next = Geometry.Distance(p, end, Path[Segment + 2]);
            if (remaining > 1.2 && (t < .99 || next >= remaining)) break;
            reach -= remaining;
            Segment++;
            if (reach < 0) break;
        }
        WorldPoint a = Path[Segment], b = Path[Segment + 1];
        Foot = Geometry.Lerp(a, b, Geometry.Project(p, a, b));
        Deviation = Foot.DistanceTo(p);
        double left = Foot.DistanceTo(b);
        if (left >= lookAhead && left > 0) return Geometry.Lerp(Foot, b, lookAhead / left);
        if (Segment + 2 >= Path.Length) return b;
        var c = Path[Segment + 2];
        double bend = Math.Abs(Geometry.Turn(Geometry.Bearing(a, b), Geometry.Bearing(b, c)));
        if (bend > 32) return b;
        var ahead = Geometry.Lerp(b, c, Math.Clamp((lookAhead - left) / Math.Max(.01, b.DistanceTo(c)), 0, 1));
        return canAdvance != null && !canAdvance(p, ahead) ? b : ahead;
    }
}
