using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Vision;

/// <summary>
/// Channel is "farmShiny.hit.minimap" or "farmShiny.hit.screen": a text key naming where the icon was seen.
/// Offsets are from the centre of the 188 px minimap crop; both are zero for a screen hit.
/// </summary>
public sealed record SpecialHit(bool Detected, string Channel, double Confidence, double OffsetX = 0, double OffsetY = 0)
{
    public static readonly SpecialHit Miss = new(false, "", 0);
    internal Rect? Bounds1080 { get; init; }
    internal string Evidence { get; init; } = "";
}

/// <summary>The special kibo icon at one scale, with the alpha mask used when matching it.</summary>
public sealed record IconPattern(Mat Image, Mat Mask)
{
    public int Width => Image.Width;
    public int Height => Image.Height;
}

/// <summary>
/// The special kibo icon on the minimap at six widths and on the world screen at three. Both are empty
/// when the file is missing or has no alpha channel: the detector then never reports a hit.
/// </summary>
public sealed class SpecialIcon : IDisposable
{
    private static readonly int[] MinimapWidths = [20, 24, 28, 32, 36, 42];
    private static readonly int[] ScreenWidths = [30, 32, 36];
    private readonly List<Mat> _owned = [];

    public IconPattern[] Minimap { get; }
    public IconPattern[] Screen { get; }

    public SpecialIcon()
    {
        using Mat? icon = Read();
        Mat? colour = null, alpha = null;
        if (icon is not null && icon.Channels() == 4)
        {
            colour = new Mat();
            Cv2.CvtColor(icon, colour, ColorConversionCodes.BGRA2BGR);
            alpha = new Mat();
            Cv2.ExtractChannel(icon, alpha, 3);
        }
        // Without alpha the icon cannot be told from the world behind it, so both channels stay off.
        if (colour is not null && alpha is not null)
            (Minimap, Screen) = (Scale(colour, alpha, MinimapWidths), Scale(colour, alpha, ScreenWidths));
        else (Minimap, Screen) = ([], []);
        Own(colour);
        Own(alpha);
    }

    private static Mat? Read()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "content", "games", GameLibrary.GameId, "farm_shiny",
            "special-kibo-icon.png");
        if (!File.Exists(path)) return null;
        using var image = Cv2.ImRead(path, ImreadModes.Unchanged);
        return image.Empty() ? null : image.Clone();
    }

    private Mat Keep(Mat image)
    {
        _owned.Add(image);
        return image;
    }

    private Mat? Own(Mat? image)
    {
        if (image is not null) Keep(image);
        return image;
    }

    /// <summary>Minimap patterns are 20..42 px wide, screen patterns 30..36 px. Heights keep the icon aspect.</summary>
    private IconPattern[] Scale(Mat colour, Mat alpha, int[] widths)
    {
        double aspect = (double)colour.Height / colour.Width;
        var result = new List<IconPattern>();
        foreach (int width in widths)
        {
            int height = Math.Max(10, (int)Math.Round(width * aspect, MidpointRounding.AwayFromZero));
            var size = new Size(width, height);
            var pattern = new Mat();
            Cv2.Resize(colour, pattern, size, 0, 0, InterpolationFlags.Area);
            var mask = new Mat();
            Cv2.Resize(alpha, mask, size, 0, 0, InterpolationFlags.Area);
            Cv2.Threshold(mask, mask, 128, 255, ThresholdTypes.Binary);
            result.Add(new(Keep(pattern), Keep(mask)));
        }
        return [.. result];
    }

    public void Dispose()
    {
        foreach (Mat image in _owned) image.Dispose();
        _owned.Clear();
    }
}

/// <summary>
/// Finds the special kibo marker on one 1920 x 1080 BGR frame. The minimap is checked first; only a
/// miss there reaches the world view. Coordinates and thresholds are fixed 1080p reference values.
/// Used by shiny farming. Patrol tracks and locates icons through DiscoverySurvey instead.
/// </summary>
internal sealed class SpecialKibo(SpecialIcon icon)
{
    public const double TemplateThreshold = 0.53, CoarseThreshold = 0.28, FineThreshold = 0.5;
    public const double MinCoolChroma = 0.06, MinGoldChroma = 0.03;

    public SpecialHit Detect(Mat frame)
    {
        var hit = DetectOnMinimap(frame);
        return hit.Detected ? hit : DetectScreen(frame);
    }

    /// <summary>Official icon at six scales inside the 188 px minimap crop, 90 px from the centre at most.</summary>
    public SpecialHit DetectOnMinimap(Mat frame)
    {
        var miss = new SpecialHit(false, "farmShiny.hit.minimap", 0);
        if (icon.Minimap.Length == 0 || frame.Cols < 238 || frame.Rows < 217) return miss;
        using var roi = frame.SubMat(29, 217, 50, 238);
        int roiWidth = roi.Cols, roiHeight = roi.Rows;
        if (roiWidth < 42 || roiHeight < 42) return miss;
        using var hsv = new Mat();
        Cv2.CvtColor(roi, hsv, ColorConversionCodes.BGR2HSV);
        using var cool = new Mat();
        using var gold = new Mat();
        Cv2.InRange(hsv, new Scalar(102, 55, 110), new Scalar(172, 255, 255), cool);
        Cv2.InRange(hsv, new Scalar(12, 85, 145), new Scalar(36, 255, 255), gold);
        double best = 0, bestX = 0, bestY = 0;
        Rect? bounds = null;
        bool detected = false;
        foreach (var pattern in icon.Minimap)
        {
            int patternWidth = pattern.Width, patternHeight = pattern.Height;
            if (patternWidth >= roiWidth || patternHeight >= roiHeight) continue;
            using var scores = new Mat();
            Cv2.MatchTemplate(roi, pattern.Image, scores, TemplateMatchModes.CCoeffNormed, pattern.Mask);
            Cv2.PatchNaNs(scores, -1.0);
            using var work = scores.Clone();
            // Two peaks per scale; each one taken is blanked before the next is read.
            for (int attempt = 0; attempt < 2; attempt++)
            {
                Cv2.MinMaxLoc(work, out _, out double peak, out _, out Point at);
                if (peak < TemplateThreshold) break;
                double offsetX = at.X + patternWidth / 2.0 - roiWidth / 2.0;
                double offsetY = at.Y + patternHeight / 2.0 - roiHeight / 2.0;
                if (double.IsFinite(peak) && offsetX * offsetX + offsetY * offsetY <= 8100 && peak > best &&
                    Chroma(cool, gold, at.X, at.Y, patternWidth, patternHeight))
                {
                    using var tile = new Mat(roi, new Rect(at.X, at.Y, patternWidth, patternHeight));
                    if (DiscoveryVision.SpecialColours(tile))
                    {
                        (best, bestX, bestY, detected) = (peak, offsetX, offsetY, true);
                        bounds = new(50 + at.X, 29 + at.Y, patternWidth, patternHeight);
                    }
                }
                Cv2.Circle(work, at, Math.Max(patternWidth, patternHeight) / 2, Scalar.All(-1.0), -1);
            }
        }
        return detected ? new(true, "farmShiny.hit.minimap", best, bestX, bestY) { Bounds1080 = bounds } : miss;
    }

    /// <summary>
    /// World marker: cool and gold candidates on a quarter-size frame locate the icon; a full-size fine
    /// match, the chroma gate, a position gate and the distance label below it have to agree.
    /// </summary>
    public SpecialHit DetectScreen(Mat frame)
    {
        var miss = new SpecialHit(false, "farmShiny.hit.screen", 0);
        int width = frame.Cols, height = frame.Rows;
        if (icon.Screen.Length == 0 || width < 640 || height < 360) return miss;
        int quarterWidth = Math.Max(160, width / 4), quarterHeight = Math.Max(90, height / 4);
        double scaleX = (double)width / quarterWidth, scaleY = (double)height / quarterHeight;
        using var quarter = new Mat();
        Cv2.Resize(frame, quarter, new Size(quarterWidth, quarterHeight), 0, 0, InterpolationFlags.Linear);
        using var hsv = new Mat();
        Cv2.CvtColor(quarter, hsv, ColorConversionCodes.BGR2HSV);
        using var cool = new Mat();
        using var gold = new Mat();
        Cv2.InRange(hsv, new Scalar(102, 35, 90), new Scalar(172, 255, 255), cool);
        Cv2.InRange(hsv, new Scalar(12, 60, 120), new Scalar(38, 255, 255), gold);
        // HUD bands never contain a world marker: left column, right column, top, minimap square, bottom.
        int left = Math.Clamp(Round(210 / scaleX), 0, quarterWidth);
        int right = Math.Clamp(Round(1640 / scaleX), 0, quarterWidth);
        int top = Math.Clamp(Round(105 / scaleY), 0, quarterHeight);
        int minimap = Math.Clamp(Round(264 / scaleX), 0, Math.Min(quarterWidth, quarterHeight));
        int bottom = Math.Clamp(Round(920 / scaleY), 0, quarterHeight);
        foreach (var mask in new[] { cool, gold })
        {
            if (left > 0) Clear(mask, 0, quarterHeight, 0, left);
            if (right < quarterWidth) Clear(mask, 0, quarterHeight, right, quarterWidth);
            if (top > 0) Clear(mask, 0, top, 0, quarterWidth);
            if (minimap > 0) Clear(mask, 0, minimap, 0, minimap);
            if (bottom < quarterHeight) Clear(mask, bottom, quarterHeight, 0, quarterWidth);
        }
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(7, 7));
        using var spreadCool = new Mat();
        using var spreadGold = new Mat();
        Cv2.Dilate(cool, spreadCool, kernel);
        Cv2.Dilate(gold, spreadGold, kernel);
        using var candidates = new Mat();
        Cv2.BitwiseAnd(spreadCool, spreadGold, candidates);
        int[,] blobs = Boxes(candidates);
        if (blobs.Length == 0) return miss;

        int xLow = 210, xHigh = Math.Min(width, 1640), yLow = 105, yHigh = Math.Min(height, 920);
        double best = 0;
        Rect? bounds = null;
        bool detected = false;
        for (int i = 0; i < blobs.GetLength(0); i++)
        {
            if (blobs[i, 4] < 2) continue;
            double qx = blobs[i, 0], qy = blobs[i, 1], qw = blobs[i, 2], qh = blobs[i, 3];
            int fromX = Math.Clamp((int)Math.Floor(qx * scaleX) - 24, xLow, xHigh - 1);
            int fromY = Math.Clamp((int)Math.Floor(qy * scaleY) - 24, yLow, yHigh - 1);
            int toX = Math.Clamp((int)Math.Ceiling((qx + qw) * scaleX) + 24, fromX + 1, xHigh);
            int toY = Math.Clamp((int)Math.Ceiling((qy + qh) * scaleY) + 24, fromY + 1, yHigh);
            int cropWidth = toX - fromX, cropHeight = toY - fromY;
            if (cropWidth < 20 || cropHeight < 20 || cropWidth > 340 || cropHeight > 340) continue;
            using var crop = frame.SubMat(fromY, toY, fromX, toX);
            using var cropHsv = new Mat();
            Cv2.CvtColor(crop, cropHsv, ColorConversionCodes.BGR2HSV);
            using var cropCool = new Mat();
            using var cropGold = new Mat();
            Cv2.InRange(cropHsv, new Scalar(102, 50, 105), new Scalar(172, 255, 255), cropCool);
            Cv2.InRange(cropHsv, new Scalar(12, 80, 140), new Scalar(38, 255, 255), cropGold);
            foreach (var pattern in icon.Screen)
            {
                int patternWidth = pattern.Width, patternHeight = pattern.Height;
                if (patternWidth > cropWidth || patternHeight > cropHeight) continue;
                using var coarse = new Mat();
                Cv2.MatchTemplate(crop, pattern.Image, coarse, TemplateMatchModes.CCoeffNormed);
                Cv2.MinMaxLoc(coarse, out _, out double coarsePeak, out _, out Point at);
                if (coarsePeak < CoarseThreshold) continue;
                // Refine inside a 4 px window around the coarse position, now with the alpha mask.
                int refineX = Math.Clamp(at.X - 4, 0, cropWidth - patternWidth);
                int refineY = Math.Clamp(at.Y - 4, 0, cropHeight - patternHeight);
                int refineRight = Math.Clamp(at.X + patternWidth + 4, refineX + patternWidth, cropWidth);
                int refineBottom = Math.Clamp(at.Y + patternHeight + 4, refineY + patternHeight, cropHeight);
                using var refine = crop.SubMat(refineY, refineBottom, refineX, refineRight);
                using var fine = new Mat();
                Cv2.MatchTemplate(refine, pattern.Image, fine, TemplateMatchModes.CCoeffNormed, pattern.Mask);
                Cv2.MinMaxLoc(fine, out _, out double peak, out _, out Point found);
                if (!double.IsFinite(peak) || peak < FineThreshold || peak <= best) continue;
                int iconX = refineX + found.X, iconY = refineY + found.Y;
                if (!Chroma(cropCool, cropGold, iconX, iconY, patternWidth, patternHeight)) continue;
                int frameX = fromX + iconX, frameY = fromY + iconY;
                if (frameX < 264 && frameY < 264) continue;
                if (!HasDistanceLabelBelow(frame, frameX, frameY, patternWidth, patternHeight)) continue;
                (best, detected) = (peak, true);
                bounds = new(frameX, frameY, patternWidth, patternHeight);
            }
        }
        return detected ? new(true, "farmShiny.hit.screen", best) { Bounds1080 = bounds } : miss;
    }

    private static int Round(double value) => (int)Math.Round(value, MidpointRounding.ToEven);

    private static void Clear(Mat mask, int rowStart, int rowEnd, int columnStart, int columnEnd)
    {
        using var part = mask.SubMat(rowStart, rowEnd, columnStart, columnEnd);
        part.SetTo(0);
    }

    /// <summary>Left, top, width, height and pixel count of every blob except the background.</summary>
    private static int[,] Boxes(Mat binary)
    {
        using var labels = new Mat();
        using var stats = new Mat();
        using var centres = new Mat();
        int count = Cv2.ConnectedComponentsWithStats(binary, labels, stats, centres);
        var blobs = new int[Math.Max(0, count - 1), 5];
        for (int i = 1; i < count; i++)
            for (int column = 0; column < 5; column++) blobs[i - 1, column] = stats.Get<int>(i, column);
        return blobs;
    }

    private static bool Chroma(Mat cool, Mat gold, int x, int y, int width, int height)
    {
        double area = Math.Max(1, width * height);
        using var coolPatch = cool.SubMat(y, y + height, x, x + width);
        using var goldPatch = gold.SubMat(y, y + height, x, x + width);
        return Cv2.CountNonZero(coolPatch) / area >= MinCoolChroma && Cv2.CountNonZero(goldPatch) / area >= MinGoldChroma;
    }

    /// <summary>
    /// A world marker carries an "N m" label: 45..480 bright, unsaturated pixels in a 28 px strip below
    /// the icon, with at least two glyph rows of 7..19 px aligned to within 6 px.
    /// </summary>
    private static bool HasDistanceLabelBelow(Mat frame, int x, int y, int width, int height)
    {
        int left = Math.Max(0, x - 16), top = Math.Min(frame.Rows - 1, y + height + 1);
        int right = Math.Min(frame.Cols, x + width + 16), bottom = Math.Min(frame.Rows, y + height + 28);
        if (right - left < 16 || bottom - top < 12) return false;
        using var strip = frame.SubMat(top, bottom, left, right);
        using var hsv = new Mat();
        Cv2.CvtColor(strip, hsv, ColorConversionCodes.BGR2HSV);
        using var white = new Mat();
        Cv2.InRange(hsv, new Scalar(0, 0, 195), new Scalar(180, 60, 255), white);
        int count = Cv2.CountNonZero(white);
        if (count < 45 || count > 480) return false;
        var glyphs = Boxes(white);
        var tops = new List<int>();
        for (int i = 0; i < glyphs.GetLength(0); i++)
            if (glyphs[i, 3] is >= 7 and <= 19 && glyphs[i, 2] is >= 2 and <= 18 && glyphs[i, 4] >= 12) tops.Add(glyphs[i, 1]);
        if (tops.Count < 2) return false;
        tops.Sort();
        int median = tops[tops.Count / 2];
        return tops.Count(top => Math.Abs(top - median) <= 6) >= 2;
    }
}
