using Apap.Core;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Vision;

/// <summary>Search a filtered north-up terrain pyramid. Terrain carries position, HUD pixels do not.</summary>
internal sealed partial class MiniSearch : IDisposable
{
    public const double DefaultScale = .5845;
    private const int Diameter = 184;
    private const int Half = 76;
    private const int Tile = 2 * Half;
    private const int Coarse = 3;
    private readonly Mat terrain;
    private readonly Mat overview = new();
    private readonly Mat ignore;
    private readonly double metersX, metersY;

    private readonly TerrainQuality quality;
    private readonly byte[] luminance;
    private readonly CameraQuality? cameraQuality;
    public int? CameraScore(WorldPoint p)
    {
        int x = (int)Math.Round(p.X / metersX), y = (int)Math.Round(p.Y / metersY);
        return x < 50 || y < 50 || x >= terrain.Width - 50 || y >= terrain.Height - 50
            ? 0 : cameraQuality?.At(x, y);
    }
    public byte TerrainScore(WorldPoint p) => quality.At(p.X / metersX, p.Y / metersY);

    public MiniSearch(Mat atlas, double metersPerPixel, double miniScale, string? cacheDirectory, string digest,
        string? bundledDirectory)
    {
        int width = (int)Math.Round(atlas.Width * metersPerPixel / miniScale);
        int height = (int)Math.Round(atlas.Height * metersPerPixel / miniScale);
        if (width < Tile || height < Tile || (long)width * height > 100_000_000)
            throw new InvalidDataException("vision.mapScale");
        metersX = atlas.Width * metersPerPixel / width;
        metersY = atlas.Height * metersPerPixel / height;
        using var scaled = new Mat();
        Cv2.Resize(atlas, scaled, new Size(width, height), interpolation: InterpolationFlags.Area);
        terrain = Texture(scaled);
        Cv2.Blur(scaled, scaled, new Size(5, 5));
        scaled.GetArray(out luminance);
        quality = new TerrainQuality(terrain, cacheDirectory, digest, bundledDirectory);
        cameraQuality = CameraQuality.Load(cacheDirectory, digest, width, height)
            ?? CameraQuality.Load(bundledDirectory, digest, width, height);
        Reduce(terrain, overview);
        ignore = new Mat(Tile, Tile, MatType.CV_8UC1, Scalar.White);
        Cv2.Circle(ignore, new Point(Half, Half), Half - 1, Scalar.Black, -1);
        Cv2.Circle(ignore, new Point(Half, Half), 12, Scalar.White, -1);
    }

    public CameraBearing? Camera(Frame frame, PixelRect area, WorldPoint point, double score)
    {
        int x = (int)Math.Round(point.X / metersX), y = (int)Math.Round(point.Y / metersY);
        if (x < 50 || y < 50 || x >= terrain.Width - 50 || y >= terrain.Height - 50) return null;
        using var source = frame.View();
        using var crop = source.Crop(area);
        using var gray = crop.Gray();
        using var normalized = new Mat();
        Cv2.Resize(gray, normalized, new Size(Diameter, Diameter), interpolation:
            area.Width > Diameter ? InterpolationFlags.Area : InterpolationFlags.Linear);
        Cv2.Blur(normalized, normalized, new Size(5, 5));
        normalized.GetArray(out byte[] hud);
        return CameraBearing.Read(luminance, terrain.Width, y * terrain.Width + x, hud, score);
    }

    internal static Mat Texture(Mat gray)
    {
        // Local contrast removes the brightness change caused by the translucent camera cone.
        using var smooth = new Mat();
        using var mean = new Mat();
        var result = new Mat();
        Cv2.GaussianBlur(gray, smooth, new Size(3, 3), .8);
        Cv2.Blur(smooth, mean, new Size(13, 13));
        Cv2.AddWeighted(smooth, 6, mean, -6, 128, result);
        return result;
    }

    private static void Reduce(Mat input, Mat target) =>
        Cv2.Resize(input, target, default, 1d / Coarse, 1d / Coarse, InterpolationFlags.Area);

    private static Mat? TerrainPatch(Frame frame, PixelRect region, Mat ignore, bool hasPrior, out bool obscured)
    {
        using var source = frame.View();
        using var crop = source.Crop(region);
        using var normalized = new Mat();
        Cv2.Resize(crop, normalized, new Size(Diameter, Diameter), interpolation:
            region.Width > Diameter ? InterpolationFlags.Area : InterpolationFlags.Linear);
        using var scaled = normalized.Gray();
        using var light = new Mat();
        Cv2.Threshold(scaled, light, 207, 255, ThresholdTypes.Binary);
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(11, 11));
        Cv2.Dilate(light, light, kernel);
        Rect box = new(Diameter / 2 - Half, Diameter / 2 - Half, Tile, Tile);
        using var mask = new Mat(light, box);
        Cv2.BitwiseOr(ignore, mask, mask);

        // Fog can hide most of the circle while a shoreline still anchors the exposed part.
        // Keep the global search conservative. With a prior, score only the remaining terrain.
        obscured = Cv2.CountNonZero(mask) > Tile * Tile * 62 / 100;
        if (obscured && !hasPrior) return null;

        // Round gold badges can dominate weak terrain, particularly over water.
        // Keep warm-coloured terrain by masking only compact icon-sized components.
        using var hue = new Mat();
        using var gold = new Mat();
        Cv2.CvtColor(normalized, hue, ColorConversionCodes.BGR2HSV);
        Cv2.InRange(hue, new Scalar(2, 55, 145), new Scalar(27, 255, 255), gold);
        Cv2.FindContours(gold, out Point[][] curves, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        foreach (var outline in curves)
        {
            Rect r = Cv2.BoundingRect(outline);
            int major = Math.Max(r.Width, r.Height), minor = Math.Min(r.Width, r.Height);
            if (major > 48 || minor < 13 || minor < .58 * major) continue;
            Cv2.Circle(light, new Point(r.X + r.Width / 2, r.Y + r.Height / 2),
                (int)(.62 * major), Scalar.White, -1);
        }
        using var texture = Texture(scaled);
        var patch = new Mat(texture, box);
        patch.SetTo(128, mask);
        return patch;
    }

    public MiniFix? Match(Frame frame, PixelRect region, WorldPoint? nearby, bool wide, CancellationToken token)
    {
        if (region.Width <= 0 || region.Height <= 0) return null;
        using var patch = TerrainPatch(frame, region, ignore, nearby.HasValue, out bool obscured);
        if (patch == null) return null;
        token.ThrowIfCancellationRequested();

        if (obscured) return MatchVisible(patch, nearby!.Value, wide);
        // Repetitive terrain favours the small masked window. A miss can still use the wider search.
        bool weak = nearby is { } last && TerrainScore(last) < 50;
        if (weak && MatchVisible(patch, nearby!.Value, wide) is { } visible) return visible;

        (Point2d best, double peak, double runner) = nearby is { } prior
            ? Around(patch, prior, wide ? 250 : 70)
            : Global(patch, token);
        WorldPoint position = Position(best);
        if (!weak && nearby is { } origin && (peak < .40 || peak - runner < .12) &&
            MatchVisible(patch, origin, wide) is { } local) return local;
        if (peak < .40) return null;
        if (peak - runner < .12) return new MiniFix(null, peak, runner, true);
        return new MiniFix(position, peak, runner, false);
    }

    private MiniFix? MatchVisible(Mat patch, WorldPoint origin, bool wide)
    {
        double radius = wide ? 36 : 22;
        var (best, peak, runner) = Around(patch, origin, radius, masked: true);
        if (!(peak is >= .46 and <= 1.001 && double.IsFinite(runner) && peak - runner >= .14)) return null;
        WorldPoint position = Position(best);
        return position.DistanceTo(origin) <= radius ? new MiniFix(position, peak, runner, false) : null;
    }

    // The atlas is registered to the crop origin plus Half. The HUD rim is a separate optical datum.
    private WorldPoint Position(Point2d best) =>
        new((best.X + Half) * metersX, (best.Y + Half) * metersY);

    // Fit each axis only at a finite interior maximum. Keep the measured peak for acceptance.
    private static Point2d Refine(Mat scores, Point p, double peak, Point offset)
    {
        double Shift(double left, double right)
        {
            double curvature = 2 * peak - left - right;
            return double.IsFinite(curvature) && curvature > 1e-6
                ? Math.Clamp(.5 * (right - left) / curvature, -.5, .5) : 0;
        }
        double x = p.X > 0 && p.X + 1 < scores.Width
            ? Shift(scores.At<float>(p.Y, p.X - 1), scores.At<float>(p.Y, p.X + 1)) : 0;
        double y = p.Y > 0 && p.Y + 1 < scores.Height
            ? Shift(scores.At<float>(p.Y - 1, p.X), scores.At<float>(p.Y + 1, p.X)) : 0;
        return new(p.X + offset.X + x, p.Y + offset.Y + y);
    }

    private (Point2d Best, double Peak, double Runner) Around(Mat patch, WorldPoint center, double radiusM, bool masked = false)
    {
        int x = (int)Math.Round(center.X / metersX), y = (int)Math.Round(center.Y / metersY);
        int rx = (int)Math.Ceiling(radiusM / metersX) + Half;
        int ry = (int)Math.Ceiling(radiusM / metersY) + Half;
        Rect bounds = new Rect(x - rx, y - ry, 2 * rx, 2 * ry).Intersect(new Rect(0, 0, terrain.Width, terrain.Height));
        if (bounds.Width < Tile || bounds.Height < Tile) return default;
        using var field = new Mat(terrain, bounds);
        using var scores = new Mat();
        if (masked)
        {
            // TerrainPatch fills the compass, icons and outer ring with neutral grey. Exclude these
            // and other textureless pixels from both the numerator and the normalisation.
            using var visible = new Mat();
            Cv2.InRange(patch, Scalar.All(128), Scalar.All(128), visible);
            Cv2.BitwiseNot(visible, visible);
            if (Cv2.CountNonZero(visible) < 1800) return default;
            Cv2.MatchTemplate(field, patch, scores, TemplateMatchModes.CCoeffNormed, visible);
        }
        else Cv2.MatchTemplate(field, patch, scores, TemplateMatchModes.CCoeffNormed);
        Cv2.MinMaxLoc(scores, out _, out double peak, out _, out Point best);
        var refined = Refine(scores, best, peak, bounds.TopLeft);
        Cv2.Circle(scores, best, 15, Scalar.All(-1), -1);
        Cv2.MinMaxLoc(scores, out _, out double runner);
        return (refined, peak, runner);
    }

    private (Point2d Best, double Peak, double Runner) Global(Mat patch, CancellationToken token)
    {
        using var reduced = new Mat();
        using var scores = new Mat();
        Reduce(patch, reduced);
        Cv2.MatchTemplate(overview, reduced, scores, TemplateMatchModes.CCoeffNormed);
        Point2d best = default;
        double peak = 0, runner = 0;
        using var precise = new Mat();
        for (int i = 0; i < 5; i++)
        {
            token.ThrowIfCancellationRequested();
            Cv2.MinMaxLoc(scores, out _, out double coarse, out _, out Point p);
            if (coarse <= 0) break;
            Cv2.Circle(scores, p, 6, Scalar.All(-1), -1);
            int left = Math.Clamp(p.X * Coarse - 6, 0, terrain.Width - Tile);
            int top = Math.Clamp(p.Y * Coarse - 6, 0, terrain.Height - Tile);
            using var field = new Mat(terrain, new Rect(left, top,
                Math.Min(Tile + 12, terrain.Width - left), Math.Min(Tile + 12, terrain.Height - top)));
            Cv2.MatchTemplate(field, patch, precise, TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(precise, out _, out double value, out _, out Point seed);
            var candidate = Refine(precise, seed, value, new Point(left, top));
            var offset = candidate - best;
            bool distinct = offset.X * offset.X + offset.Y * offset.Y > 225;
            if (value > peak)
            {
                if (distinct) runner = peak;
                peak = value;
                best = candidate;
            }
            else if (distinct)
                runner = Math.Max(runner, value);
        }
        return (best, peak, runner);
    }

    public void Dispose()
    {
        overview.Dispose();
        terrain.Dispose();
        ignore.Dispose();
    }
}
