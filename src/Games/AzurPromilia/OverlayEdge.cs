using Apap.Core;

namespace Apap.Games.AzurPromilia;

public sealed record OverlayPin(WorldPoint Position, string Layer, Discovery? Scan = null, WikiPoint? Wiki = null, bool Done = false)
{
    public bool Egg => Layer is "discovery.egg" or "refresh_egg" or "fixed_egg";
    public bool Capturable => Scan != null && Layer is ("discovery.egg" or "discovery.special");

    // A normal shortcut toggles the latest state. A click or custom mark confirms the displayed state only.
    public string? ReviewChange(Discovery current, bool toggle) => current.Review switch
    {
        "caught" when toggle || Done => "",
        null or "" when toggle || !Done => "caught",
        _ => null
    };

    public static string[] NormalizeTargets(string[]? targets)
    {
        var slots = new string[10];
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < slots.Length; i++)
        {
            var value = targets?.ElementAtOrDefault(i)?.Trim() ?? "";
            if (value.StartsWith("kibo:", StringComparison.Ordinal))
            {
                var name = value[5..].Trim();
                value = name.Length is > 0 and <= 48 ? "kibo:" + name : "";
            }
            else if (value is not ("discovery.special" or "discovery.egg" or "chest" or "daily_chest" or
                "astraxiom" or "wumi" or "viewpoint" or "reading" or "challenge" or "kibo_puzzle" or
                "repair" or "altar_part" or "other_play" or "kibo" or "refresh_egg" or "fixed_egg")) value = "";
            slots[i] = used.Add(value) ? value : "";
        }
        return slots;
    }

    public static OverlayPin[] CustomPins(IEnumerable<OverlayPin> scans, WikiMap? map, AtlasInfo atlas,
        string[] targets, HashSet<string> collected) =>
        [.. scans.Where(p => targets.Contains(p.Layer) && !p.Done),
         .. (map?.Targets(atlas, targets, collected) ?? []).Select(p => new OverlayPin(p.Position(atlas), p.Layer, Wiki: p))];

    public static OverlayPin? CustomMark(OverlayPin? nearest, OverlayPin? previous, long elapsed,
        WorldPoint atPress, WorldPoint current)
    {
        if (elapsed < 0) return null;
        var pin = previous != null && elapsed <= 3000 && atPress.DistanceTo(previous.Position) <= 75
            ? previous with { Done = true } : nearest;
        return pin != null && atPress.DistanceTo(pin.Position) <= 75 && current.DistanceTo(pin.Position) <= 75 ? pin : null;
    }

    public static string NextMode(string mode, bool hasCustom = false) => mode switch
    {
        "special" => "egg", "egg" => "both", "both" when hasCustom => "custom",
        "both" or "custom" => "none", _ => "special"
    };

    public static OverlayPin? Nearest(IEnumerable<OverlayPin> pins, WorldPoint player, string? mode = null,
        double maxMeters = double.PositiveInfinity)
    {
        OverlayPin? nearest = null;
        foreach (var pin in pins)
        {
            if (mode != null && pin.Done) continue;
            bool matches = mode switch
            {
                "custom" => true, // CustomPins already selected scan and Wiki candidates.
                null or "both" => pin.Capturable,
                "special" => pin.Capturable && pin.Layer == "discovery.special",
                "egg" => pin.Capturable && pin.Egg,
                _ => false
            };
            if (!matches) continue;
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
