using Apap.Core;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Vision;

public readonly record struct IconHit(string Kind, double Dx, double Dy, double Score, bool InWorld)
{
    // Live, per-icon crop. Archive replay has no world pixels.
    internal PixelRect? RangeBox { get; init; }
}

/// <summary>Four icon colour profiles shared by live patrol and archive review.</summary>
public sealed class DiscoveryVision : IDisposable
{
    public const string Egg = "discovery.egg", Special = "discovery.special";
    public bool UsesBundledProfile { get; }
    public string? Fingerprint { get; private set; }
    private readonly Mat _egg, _special, _worldEgg, _worldSpecial;
    private readonly Mat _eggProbe = new(), _specialProbe = new();
    private DiscoveryVision(byte[] bytes, bool bundled)
    {
        UsesBundledProfile = bundled;
        int offset = 8;
        Mat Read(int width, int height)
        {
            using var m = Mat.FromPixelData(height, width, MatType.CV_8UC3, bytes.AsSpan(offset, width * height * 3).ToArray());
            offset += width * height * 3;
            return m.Clone();
        }
        _egg = Read(19, 23);
        _special = Read(21, 23);
        _worldEgg = Read(24, 30);
        _worldSpecial = Read(29, 31);
        Cv2.Resize(_worldEgg, _eggProbe, new Size(6, 8), interpolation: InterpolationFlags.Area);
        Cv2.Resize(_worldSpecial, _specialProbe, new Size(7, 8), interpolation: InterpolationFlags.Area);
    }

    public static DiscoveryVision? Open(string? modelRoot, string? bundledVisualRoot = null)
    {
        if (TryOpen(modelRoot, bundled: false) is { } local) return local;
        // Workshop screen packs can replace the active rules but do not carry binary profiles.
        bundledVisualRoot ??= Path.Combine(AppContext.BaseDirectory, "content", "games", GameLibrary.GameId, "visual");
        return TryOpen(Path.Combine(bundledVisualRoot, "common"), bundled: true);
    }

    private static DiscoveryVision? TryOpen(string? modelRoot, bool bundled)
    {
        if (string.IsNullOrEmpty(modelRoot)) return null;
        var file = new FileInfo(Path.Combine(modelRoot, "discovery", "profile-v1.bin"));
        try
        {
            if (!file.Exists || file.Length != 7625) return null;
            var data = File.ReadAllBytes(file.FullName);
            return data.Length == 7625 && data.AsSpan(0, 8).SequenceEqual("APAPVIS1"u8) ? new(data, bundled) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OpenCVException) { return null; }
    }

    // A glowing egg can correlate with the special silhouette. Check colour coverage, centre and outline.
    private static bool Accept(Mat field, Mat pattern, Point p, bool special, bool world)
    {
        using var tile = new Mat(field, new Rect(p.X, p.Y, pattern.Width, pattern.Height));
        double error = Cv2.Norm(tile, pattern, NormTypes.L1) / (tile.Total() * 3);
        if (error > (world ? 39 : special ? 35 : 44)) return false;
        using var centre = new Mat(tile, new Rect(tile.Width / 2 - 4, tile.Height / 2 - 4, 9, 9));
        var c = Cv2.Mean(centre);
        double b = c.Val0, g = c.Val1, r = c.Val2;
        if (special ? (b < (world ? 175 : 200) || b - r < 11 || b - g < 21 || Math.Abs(g - r) > 45)
            : (r < 157 || r - b < 32 || g - b < 22)) return false;
        int count = 0, height = tile.Height, width = tile.Width;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            var pix = tile.At<Vec3b>(y, x);
            if (special ? pix.Item0 > pix.Item2 + 10 && pix.Item0 > pix.Item1 + 8 && pix.Item2 > 89 && pix.Item0 > 135
                        : pix.Item2 > pix.Item0 + 40 && pix.Item2 > pix.Item1 + 12 && pix.Item2 > 140) count++;
        }
        return count >= tile.Total() * (world ? .13 : special ? .15 : .10) &&
            (!special || world || SpecialColours(tile));
    }

    // Blue mushroom caps can match both the silhouette and the cool centre.
    // Look for the violet upper body and gold foot inside the same icon, not
    // the player arrow or a neighbouring quest pin elsewhere in the crop.
    internal static bool SpecialColours(Mat tile)
    {
        int foot = 0, violet = 0, height = tile.Height, width = tile.Width;
        int split = height * 2 / 3;
        for (int y = 0; y < height; y++)
        for (int x = width / 8; x < width * 7 / 8; x++)
        {
            var pixel = tile.At<Vec3b>(y, x);
            int b = pixel.Item0, g = pixel.Item1, r = pixel.Item2;
            if (y < split && b >= 195 && b - g >= 30 && r - g >= 9) violet++;
            if (y >= split && r > 160 && r - b > 38 && g - b > 12) foot++;
        }
        int minimum = Math.Max(4, width * height / 100);
        return foot >= minimum && violet >= minimum;
    }

    // A pulsing egg can lose its template contrast. Keep this weak signal separate from
    // ordinary hits: only patrol JPEG review may use it, after checking the site catalog.
    private static bool EggPulse(Mat map, int x, int y)
    {
        int core = 0, halo = 0, violet = 0;
        for (int j = -17; j <= 17; j++)
        for (int i = -17; i <= 17; i++)
        {
            int d = i * i + j * j;
            if (d > 289) continue;
            var pixel = map.At<Vec3b>(y + j, x + i);
            int b = pixel.Item0, g = pixel.Item1, r = pixel.Item2;
            if (d <= 64 && r > 225 && g > 199 && b < 192 && g - b > 45) core++;
            if (d > 144 && r > 200 && g > 125 && r - b > 66 && g - b > 28) halo++;
            if (d < 196 && j < 2 && b > 175 && b - g >= 25 && r - g >= 6) violet++;
        }
        return core >= 135 && halo >= 200 && violet < 4;
    }

    private static void FindMini(Mat map, Mat pattern, bool special, List<IconHit> hits,
        List<IconHit>? pulses = null)
    {
        using var scores = new Mat();
        Cv2.MatchTemplate(map, pattern, scores, TemplateMatchModes.CCoeffNormed);
        for (int i = 0; i < 8; i++)
        {
            Cv2.MinMaxLoc(scores, out _, out double peak, out _, out Point p);
            if (peak < (special ? .57 : pulses == null ? .69 : .58)) break;
            Cv2.Circle(scores, p, 12, Scalar.All(-1), -1);
            double dx = p.X + (pattern.Width - 1) * .5 - (92 + Compass.OffsetX);
            double dy = p.Y + (pattern.Height - 1) * .5 - (92 + Compass.OffsetY);
            double radius = double.Hypot(dx, dy);
            if (radius > 74) continue;
            if ((special || peak >= .69) && Accept(map, pattern, p, special, false))
                hits.Add(new(special ? Special : Egg, dx, dy, peak, false));
            else if (pulses != null && !special && radius >= PatrolMark.ClipRadius &&
                !hits.Any(h => double.Hypot(h.Dx - dx, h.Dy - dy) <= 12) &&
                EggPulse(map, p.X + pattern.Width / 2, p.Y + pattern.Height / 2))
                pulses.Add(new(Egg, dx, dy, peak, false));
        }
    }

    // Only the independent diagnostic reader supplies a sink. Normal scans retain their
    // minimap-first budget and never claim a world-only candidate as a discovery.
    internal List<(string Kind, Rect Bounds, double Score)>? WorldBoxes { get; set; }
    internal bool InspectUnpaired { get; set; }

    // Require a distinct world icon for every same-kind minimap candidate. A single world icon
    // cannot identify which of two candidates is real. Focused icons are drawn 22% larger.
    private bool WorldMatch(Mat field, Mat coarse, Mat pattern, Mat probe, bool special, Rect exclude,
        int needed, out Point? unique)
    {
        unique = null;
        if (needed == 0 && !InspectUnpaired) return false;
        var matches = new List<Point>();
        int limit = Math.Max(2, needed);
        if (MatchSize(field, coarse, pattern, probe, special, exclude, limit, matches)) return needed > 0;
        using var enlarged = new Mat();
        using var enlargedProbe = new Mat();
        Cv2.Resize(pattern, enlarged, default, 1.22, 1.22);
        Cv2.Resize(enlarged, enlargedProbe, default, .25, .25, InterpolationFlags.Area);
        MatchSize(field, coarse, enlarged, enlargedProbe, special, exclude, limit, matches);
        if (matches.Count == 1 && needed == 1) unique = matches[0];
        return needed > 0 && matches.Count >= needed;
    }

    private bool MatchSize(Mat field, Mat coarse, Mat pattern, Mat probe, bool special, Rect exclude,
        int needed, List<Point> matches)
    {
        using var scores = new Mat();
        Cv2.MatchTemplate(coarse, probe, scores, TemplateMatchModes.CCoeffNormed);
        using var high = new Mat();
        for (int candidate = 0; candidate < 14; candidate++)
        {
            Cv2.MinMaxLoc(scores, out _, out double peak, out _, out Point p);
            if (peak < .48) return false;
            Cv2.Circle(scores, p, 5, Scalar.All(-1), -1);
            var box = new Rect(p.X * 4 - 7, p.Y * 4 - 7, pattern.Width + 14, pattern.Height + 14)
                .Intersect(new Rect(0, 0, field.Width, field.Height));
            if (box.Width < pattern.Width || box.Height < pattern.Height || box.IntersectsWith(exclude)) continue;
            using var tile = new Mat(field, box);
            Cv2.MatchTemplate(tile, pattern, high, TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(high, out _, out peak, out _, out Point fine);
            if (peak < .66 || !Accept(tile, pattern, fine, special, true)) continue;
            var center = new Point(box.X + fine.X + pattern.Width / 2, box.Y + fine.Y + pattern.Height / 2);
            if (matches.Any(m => Math.Abs(center.X - m.X) < 15 && Math.Abs(center.Y - m.Y) < 15)) continue;
            matches.Add(center);
            WorldBoxes?.Add((special ? Special : Egg,
                new Rect(box.X + fine.X, box.Y + fine.Y, pattern.Width, pattern.Height), peak));
            if (matches.Count >= needed) return true;
        }
        return false;
    }

    /// <summary>Offsets are in the same 184-pixel reference diameter as terrain matching.</summary>
    public IconHit[] Observe(Frame frame, PixelRect region, bool miniOnly = false, bool specialOnly = false) =>
        Observe(frame, region, miniOnly, specialOnly, null);

    internal IconHit[] ReviewMini(Frame frame, List<IconHit> pulses) =>
        Observe(frame, frame.Content, true, false, pulses);

    private IconHit[] Observe(Frame frame, PixelRect region, bool miniOnly, bool specialOnly, List<IconHit>? pulses)
    {
        WorldBoxes?.Clear();
        if (region.Width <= 1 || region.Height <= 1 || region.Intersect(frame.Content) != region) return [];
        using var pixels = frame.View();
        using var crop = pixels.Crop(region);
        using var reference = new Mat();
        using var map = new Mat();
        Cv2.Resize(crop, reference, new Size(184, 184), interpolation:
            crop.Width > 184 ? InterpolationFlags.Area : InterpolationFlags.Linear);
        Cv2.CvtColor(reference, map, ColorConversionCodes.BGRA2BGR);
        List<IconHit> hits = [];
        FindMini(map, _special, true, hits);
        if (!specialOnly) FindMini(map, _egg, false, hits, pulses);
        // Hash the normalized crop, never the icon template. Two poses cannot be hundreds
        // of metres apart while the entire minimap, down to its terrain pixels, is identical.
        Fingerprint = null;
        if (hits.Count != 0 && map.GetArray(out Vec3b[] data))
            Fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Runtime.InteropServices.MemoryMarshal.AsBytes(data.AsSpan())));
        if (miniOnly || hits.Count == 0 && !InspectUnpaired) return [.. hits];
        using var area = pixels.Crop(frame.Content);
        double ratio = 1080d / area.Height;
        int width = (int)Math.Round(ratio * area.Width / 4) * 4;
        if (width is < 400 or > 5120) return [.. hits];
        var exclude = new Rect((int)((region.X - frame.Content.X) * ratio) - 24,
            (int)((region.Y - frame.Content.Y) * ratio) - 24, (int)(region.Width * ratio) + 48,
            (int)(region.Height * ratio) + 48);
        using var scaled = new Mat();
        using var world = new Mat();
        using var coarse = new Mat();
        Cv2.Resize(area, scaled, new Size(width, 1080), interpolation:
            area.Height > 1080 ? InterpolationFlags.Area : InterpolationFlags.Linear);
        Cv2.CvtColor(scaled, world, ColorConversionCodes.BGRA2BGR);
        Cv2.Resize(world, coarse, new Size(width / 4, 270), interpolation: InterpolationFlags.Area);
        int eggs = hits.Count(h => h.Kind == Egg);
        bool egg = WorldMatch(world, coarse, _worldEgg, _eggProbe, false, exclude, eggs, out var eggCenter);
        bool sp = WorldMatch(world, coarse, _worldSpecial, _specialProbe, true, exclude, hits.Count - eggs, out var specialCenter);
        PixelRect? Box(Point? point)
        {
            if (point is not { } center) return null;
            int Scale(int v) => (int)Math.Round(v / ratio);
            var box = new PixelRect(frame.Content.X + Scale(center.X - 42), frame.Content.Y + Scale(center.Y + 11),
                Scale(84), Scale(42));
            return box.Intersect(frame.Content) == box ? box : null;
        }
        // WorldMatch exposes a centre only for one-to-one matches of that kind.
        var specialBox = Box(specialCenter);
        var eggBox = Box(eggCenter);
        if (specialBox is { } a && eggBox is { } b && a.Intersect(b) is { Width: > 0, Height: > 0 })
            specialBox = eggBox = null;
        return hits.Select(h => h with {
            InWorld = h.Kind == Special ? sp : egg,
            RangeBox = double.Hypot(h.Dx, h.Dy) < 64 ? null : h.Kind == Special ? specialBox : eggBox
        }).ToArray();
    }

    public void Dispose()
    {
        _egg.Dispose();
        _special.Dispose();
        _worldEgg.Dispose();
        _worldSpecial.Dispose();
        _eggProbe.Dispose();
        _specialProbe.Dispose();
    }
}
