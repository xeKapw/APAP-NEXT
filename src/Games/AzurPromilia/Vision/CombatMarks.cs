using Apap.Core;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Vision;

internal static class CombatMarks
{
    public static (bool Locked, bool Combo)? Read(Frame frame, ScreenRules rules)
    {
        var rect = frame.Content;
        if (rect.Width < 640 || rect.Height < 360 ||
            !rules.Templates.TryGetValue("lockStar", out var star) ||
            !rules.Templates.TryGetValue("comboLabel", out var combo) ||
            star.Pattern.Channels() != 4 || combo.Pattern.Channels() != 4) return null;
        var fieldBounds = rules.Areas[star.Rule.Area].Bounds(rect);
        var zoneBounds = rules.Areas[combo.Rule.Area].Bounds(rect);
        if (fieldBounds.Width < star.Pattern.Width || fieldBounds.Height < star.Pattern.Height ||
            zoneBounds.Width <= Math.Max(24, combo.Pattern.Width * rect.Width / 1920d) + 2 ||
            zoneBounds.Height <= Math.Max(10, combo.Pattern.Height * rect.Height / 1080d) + 2) return null;
        using var image = frame.View();
        using var field = image.Crop(fieldBounds);
        using var zone = image.Crop(zoneBounds);
        return (FindStar(field, star.Pattern, star.Rule.MinScore, rect) != null,
            Combo(zone, combo.Pattern, combo.Rule.MinScore, rect));
    }

    public static Point? Star1080(Frame frame, ScreenRules rules)
    {
        var rect = frame.Content;
        if (rect.Width < 640 || rect.Height < 360 || !rules.Templates.TryGetValue("lockStar", out var star) ||
            star.Pattern.Channels() != 4) return null;
        var bounds = rules.Areas[star.Rule.Area].Bounds(rect);
        if (bounds.Width < star.Pattern.Width || bounds.Height < star.Pattern.Height) return null;
        using var image = frame.View();
        using var field = image.Crop(bounds);
        if (FindStar(field, star.Pattern, star.Rule.MinScore, rect) is not { } p) return null;
        return new((int)Math.Round((bounds.X - rect.X + p.X) * 1920d / rect.Width),
            (int)Math.Round((bounds.Y - rect.Y + p.Y) * 1080d / rect.Height));
    }

    public static bool? ReadLockCrop(Frame frame, ScreenRules rules)
    {
        if (!rules.Templates.TryGetValue("lockStar", out var star) || star.Pattern.Channels() != 4) return null;
        using var image = frame.View();
        using var field = image.Crop(frame.Content);
        return FindStar(field, star.Pattern, star.Rule.MinScore, null) != null;
    }

    private static Point? FindStar(Mat field, Mat pattern, double threshold, PixelRect? content)
    {
        using var white = new Mat();
        Cv2.InRange(field, new Scalar(240, 240, 245, 0), Scalar.All(255), white);
        using var labels = new Mat();
        using var stats = new Mat();
        using var centers = new Mat();
        int count = Cv2.ConnectedComponentsWithStats(white, labels, stats, centers);
        using var patch = new Mat();
        for (int i = 1; i < count; i++)
        {
            int w = stats.At<int>(i, 2), h = stats.At<int>(i, 3), size = stats.At<int>(i, 4);
            if (w is < 8 or > 180 || h is < 8 or > 180 || size is < 36 or > 2400 ||
                (double)w / h is < .65 or > 1.55 || (double)size / (w * h) < .04) continue;
            // Compression can hide the tips of a small star. A dense core
            // needs a local halo, not just red scenery elsewhere in the crop.
            bool dense = size > w * h * .48;
            if (dense && (Math.Max(w, h) > 14 || size > w * h * .85)) continue;
            double x = centers.At<double>(i, 0), y = centers.At<double>(i, 1);
            if (content is { } screen && Hud(x / screen.Width, y / screen.Height)) continue;
            int radius = Math.Max(10, (int)Math.Round(Math.Max(w, h) * .68));
            var box = new Rect((int)Math.Round(x) - radius, (int)Math.Round(y) - radius,
                radius * 2 + 1, radius * 2 + 1);
            if (box.X < 0 || box.Y < 0 || box.Right > field.Width || box.Bottom > field.Height) continue;
            using var crop = new Mat(field, box);
            Cv2.Resize(crop, patch, pattern.Size(), interpolation: InterpolationFlags.Area);
            double score = StarScore(patch, pattern);
            if (score < threshold || dense && !LocalHalo(crop, radius) || !HasGlow(field, (int)x, (int)y, score)) continue;
            if (h <= 26 && EmptyBar(field, stats.At<int>(i, 0) + w + 1, stats.At<int>(i, 1), Math.Min(h, 14)))
                continue;
            return new((int)Math.Round(x), (int)Math.Round(y));
        }
        return null;
    }

    private static bool Hud(double x, double y) =>
        x < .145 && y < .235 || x <= 90d / 1920 && y is >= 220d / 1080 and <= 380d / 1080 ||
        x > .65 && y < .11 || x > .86 && y < .48 || x < .22 && y > .84 ||
        x is > .25 and < .75 && y > .875 || x > .78 && y > .80;

    // Correlate the minimum colour channel over the opaque star pixels.
    private static double StarScore(Mat patch, Mat pattern)
    {
        double n = 0, a = 0, b = 0, aa = 0, bb = 0, ab = 0;
        int height = pattern.Height, width = pattern.Width;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            var t = pattern.At<Vec4b>(y, x);
            if (t.Item3 <= 128) continue;
            var p = patch.At<Vec4b>(y, x);
            int u = Math.Min(t.Item0, Math.Min(t.Item1, t.Item2));
            int v = Math.Min(p.Item0, Math.Min(p.Item1, p.Item2));
            n++;
            a += u;
            b += v;
            aa += u * u;
            bb += v * v;
            ab += u * v;
        }
        double norm = Math.Sqrt((n * aa - a * a) * (n * bb - b * b));
        return norm > 0 ? (n * ab - a * b) / norm : 0;
    }

    // Video chroma subsampling darkens this red on blue backgrounds.
    internal static bool HaloPixel(int b, int g, int r) => r >= 100 && g < 175 && r - g >= 38 && r - b >= 14;

    private static bool LocalHalo(Mat crop, int radius)
    {
        int red = 0, samples = 0;
        for (int y = -radius; y <= radius; y++)
        for (int x = -radius; x <= radius; x++)
        {
            int d2 = x * x + y * y;
            if (4 * d2 < radius * radius || d2 > radius * radius) continue;
            var p = crop.At<Vec4b>(radius + y, radius + x);
            if (HaloPixel(p.Item0, p.Item1, p.Item2)) red++;
            samples++;
        }
        return 4 * red >= samples;
    }

    private static bool HasGlow(Mat field, int cx, int cy, double score)
    {
        Span<int> quadrants = stackalloc int[4];
        quadrants.Clear();
        int inner = 0, outer = 0, innerSize = 0, outerSize = 0;
        int radius = score >= .68 ? 30 : 46;
        int endY = Math.Min(field.Height, cy + radius), endX = Math.Min(field.Width, cx + radius);
        for (int y = Math.Max(0, cy - radius); y < endY; y++)
        for (int x = Math.Max(0, cx - radius); x < endX; x++)
        {
            bool center = x - cx is >= -30 and < 30 && y - cy is >= -30 and < 30;
            if (center) innerSize++;
            else outerSize++;
            var p = field.At<Vec4b>(y, x);
            if (p.Item2 < 135 || p.Item2 - p.Item0 < 32 || p.Item2 - p.Item1 < 24) continue;
            if (!center) { outer++; continue; }
            inner++;
            quadrants[(x < cx ? 0 : 1) + (y < cy ? 0 : 2)]++;
        }
        if (inner < (score >= .68 ? 45 : 75)) return false;
        foreach (int count in quadrants) if (count < 6) return false;
        return outerSize < 400 || outer <= .3 * outerSize || inner * outerSize >= 1.45 * outer * innerSize;
    }

    private static bool EmptyBar(Mat field, int left, int top, int height)
    {
        int width = Math.Min(72, field.Width - left);
        if (width < 32) return false;
        int run = 0, gaps = 0;
        for (int x = left; x < left + width; x++)
        {
            int dark = 0;
            for (int y = top; y < top + height; y++)
            {
                var p = field.At<Vec4b>(y, x);
                int max = Math.Max(p.Item0, Math.Max(p.Item1, p.Item2));
                if (max <= 132 && max - Math.Min(p.Item0, Math.Min(p.Item1, p.Item2)) <= 40) dark++;
            }
            if (dark >= .58 * height) { run++; gaps = 0; }
            else if (++gaps > 3) break;
        }
        if (run < 24) return false;
        double Brightness(int start, int rows)
        {
            int total = 0;
            for (int y = start; y < start + rows; y++)
            for (int x = left; x < left + run; x++)
            {
                var p = field.At<Vec4b>(y, x);
                total += Math.Max(p.Item0, Math.Max(p.Item1, p.Item2));
            }
            return (double)total / (run * rows);
        }
        double floor = Brightness(top, height) + 15;
        return top >= 4 && Brightness(top - 4, 3) >= floor ||
            top + height + 4 <= field.Height && Brightness(top + height + 1, 3) >= floor;
    }

    private static void Features(Mat image, Mat edge, Mat gold)
    {
        using var gray = image.Gray();
        using var dx = new Mat();
        using var dy = new Mat();
        Cv2.Sobel(gray, dx, MatType.CV_32F, 1, 0);
        Cv2.Sobel(gray, dy, MatType.CV_32F, 0, 1);
        Cv2.Magnitude(dx, dy, edge);
        using var hsv = new Mat();
        Cv2.CvtColor(image, hsv, ColorConversionCodes.BGR2HSV);
        Cv2.InRange(hsv, new Scalar(10, 50, 195), new Scalar(36, 210, 255), gold);
    }

    private static bool Combo(Mat zone, Mat raw, double threshold, PixelRect content)
    {
        var size = new Size(Math.Max(24, (int)Math.Round(raw.Width * content.Width / 1920d)),
            Math.Max(10, (int)Math.Round(raw.Height * content.Height / 1080d)));
        if (zone.Width <= size.Width + 2 || zone.Height <= size.Height + 2) return false;
        using var pattern = new Mat();
        Cv2.Resize(raw, pattern, size, interpolation: content.Width < 1920 ? InterpolationFlags.Area : InterpolationFlags.Linear);
        using var alpha = new Mat();
        Cv2.ExtractChannel(pattern, alpha, 3);
        Cv2.Threshold(alpha, alpha, 127, 255, ThresholdTypes.Binary);
        using var templateEdge = new Mat();
        using var templateGold = new Mat();
        using var edge = new Mat();
        using var gold = new Mat();
        Features(pattern, templateEdge, templateGold);
        Features(zone, edge, gold);
        using var binary = new Mat();
        using var edges = new Mat();
        Cv2.BitwiseAnd(templateGold, alpha, templateGold);
        Cv2.MatchTemplate(gold, templateGold, binary, TemplateMatchModes.CCoeffNormed);
        Cv2.MinMaxLoc(binary, out _, out double high);
        if (high < .42) return false;
        Cv2.MatchTemplate(edge, templateEdge, edges, TemplateMatchModes.CCoeffNormed, alpha);
        using var scores = new Mat();
        using var valid = new Mat();
        Cv2.InRange(edges, Scalar.All(-1), Scalar.All(1), valid);
        Cv2.AddWeighted(edges, .55, binary, .45, 0, scores);
        Cv2.MinMaxLoc(scores, out _, out double best, out _, out Point at, valid);
        return best >= threshold && edges.At<float>(at.Y, at.X) >= .45 && binary.At<float>(at.Y, at.X) >= .42;
    }
}
