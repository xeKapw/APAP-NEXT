using Apap.Core;

namespace Apap.Games.AzurPromilia;

public sealed record OverlayPin(WorldPoint Position, string Layer, Discovery? Scan = null, WikiPoint? Wiki = null, bool Done = false)
{
    public bool Egg => Layer is "discovery.egg" or "refresh_egg" or "fixed_egg";
    public bool Capturable => Scan != null && Layer is ("discovery.egg" or "discovery.special");

    public static string NextMode(string mode) => mode switch
    {
        "special" => "egg", "egg" => "both", "both" => "none", _ => "special"
    };

    public static OverlayPin? Nearest(IEnumerable<OverlayPin> pins, WorldPoint player, string? mode = null,
        double maxMeters = double.PositiveInfinity)
    {
        OverlayPin? nearest = null;
        foreach (var pin in pins)
        {
            if (!pin.Capturable || mode != null && pin.Done) continue;
            if (mode != null && !(mode switch
                { "special" => pin.Layer == "discovery.special", "egg" => pin.Egg,
                    "both" => pin.Egg || pin.Layer == "discovery.special", _ => false })) continue;
            double meters = player.DistanceTo(pin.Position);
            if (meters > maxMeters || !double.IsFinite(meters) || nearest != null && meters == maxMeters) continue;
            nearest = pin;
            maxMeters = meters;
        }
        return nearest;
    }

    public bool PreferTeleport(WorldPoint player, IEnumerable<KiboSite> teleports, double metersPerPixel)
    {
        double direct = player.DistanceTo(Position);
        // Map interaction and loading cost roughly the time needed to fly 100 meters.
        return teleports.Any(t => t.Teleportable &&
            Position.DistanceTo(new(t.X * metersPerPixel, t.Y * metersPerPixel)) + 100 < direct);
    }
}

// Display only. Never publish a retained position back to navigation or discovery.
public sealed class OverlayPose
{
    private WorldPoint? _last;
    private long _at;
    public void Reset() => _last = null;

    public (WorldPoint? Point, bool Dim) Read(long now, long stamp, WorldPoint? measured)
    {
        if (measured.HasValue && stamp <= now) (_last, _at) = (measured, stamp);
        long age = now - _at;
        if (age is < 0 or >= 1000) Reset();
        return (_last, _last.HasValue && age >= 500);
    }
}

public static class OverlayEdge
{
    // Intersect the bearing ray with the inset rounded square, in pixels relative to the player.
    public static (double X, double Y)? Project(double dx, double dy, double width, double inset, double radius)
    {
        double extent = width / 2 - inset, longest = Math.Max(Math.Abs(dx), Math.Abs(dy));
        if (!(extent > 0 && longest > 0 && double.IsFinite(longest))) return null;
        double t = extent / longest;
        double corner = Math.Max(0, radius - inset), flat = extent - corner;
        if (Math.Min(Math.Abs(dx), Math.Abs(dy)) * t > flat)
        {
            double a = dx * dx + dy * dy, b = flat * (Math.Abs(dx) + Math.Abs(dy));
            t = (b + Math.Sqrt(Math.Max(0, b * b - a * (2 * flat * flat - corner * corner)))) / a;
        }
        return t < 1 ? (dx * t, dy * t) : null;
    }
}
