using System.Runtime.InteropServices;
using Apap.Core;
using Apap.Games.AzurPromilia.Vision;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Minigames;

/// <summary>Detector-normalized layout: every crop is warped into the fixed 1920x1080 space, never stretching the full frame.</summary>
public sealed record RhythmLayout(int Width, int Height, double Scale, double XOffset, double YOffset,
    IReadOnlyList<(double X, double Y)> Legend)
{
    private static readonly (double X, double Y)[] NoLegend = [];

    public static RhythmLayout ForFrame(int width, int height)
    {
        double scale = Math.Min(width / 1920.0, height / 1080.0);
        return new RhythmLayout(width, height, scale, (width - 1920 * scale) / 2.0,
            (height - 1080 * scale) / 2.0, NoLegend);
    }

    /// <summary>Warp just the requested normalized ROI (OpenCV's default linear, zero border).</summary>
    public Mat Crop(Frame frame, int x1, int y1, int x2, int y2)
    {
        using var view = frame.View();
        using var transform = new Mat(2, 3, MatType.CV_32FC1);
        transform.Set(0, 0, (float)(1.0 / Scale));
        transform.Set(0, 1, 0f);
        transform.Set(0, 2, (float)(-XOffset / Scale - x1));
        transform.Set(1, 0, 0f);
        transform.Set(1, 1, (float)(1.0 / Scale));
        transform.Set(1, 2, (float)(-YOffset / Scale - y1));
        using var warped = new Mat();
        Cv2.WarpAffine(view, warped, transform, new Size(x2 - x1, y2 - y1));
        var bgr = new Mat();
        Cv2.CvtColor(warped, bgr, ColorConversionCodes.BGRA2BGR);
        return bgr;
    }
}

/// <summary>Result of the full ok-ap rhythm detector (rich notes retain <see cref="RhythmMark.Clipped"/>).</summary>
public sealed record RhythmRead(bool Active, IReadOnlyList<RhythmMark> Notes);

/// <summary>
/// Port of ok-ap's RhythmDetector: legend-anchored layout, normalized ROIs, colour/shape
/// glyph heads, holds, tail caps and covered-body recovery. No input is sent here.
/// </summary>
public sealed class RhythmVision : IDisposable
{
    public const double JudgeX = 587.0;
    private static readonly double[] LegendY = [678, 726, 774];
    private static readonly Scalar WhiteLegendLow = new(0, 0, 225), WhiteLegendHigh = new(179, 45, 255);
    private static readonly Scalar WhiteHeadLow = new(0, 0, 245), WhiteHeadHigh = new(179, 30, 255);

    private static readonly ColorRule[] Colors =
    [
        new("blue", new Scalar(85, 45, 150), new Scalar(112, 220, 255), 125),
        new("red", new Scalar(155, 45, 150), new Scalar(179, 220, 255), 95),
        new("purple", new Scalar(113, 45, 150), new Scalar(145, 220, 255), 105)
    ];

    private readonly Dictionary<string, Mat> _glyphs = [];
    private RhythmLayout? _layout;
    private Frame? _cacheFrame;
    private RhythmRead? _cache;

    public RhythmLayout? Layout => _layout;

    public bool IsActive(Frame? frame)
    {
        if (!Valid(frame))
        {
            _layout = null;
            return false;
        }
        if (_layout is { } layout && layout.Width == frame!.Width && layout.Height == frame.Height &&
            LegendVisible(frame, layout)) return true;
        _layout = FindLayout(frame!);
        return _layout is not null;
    }

    /// <summary>Legacy entry point kept for existing callers; note clipped is only available from <see cref="Inspect"/>.</summary>
    public (bool Active, List<RhythmNote> Notes) Read(Frame frame)
    {
        var read = Inspect(frame);
        var notes = new List<RhythmNote>(read.Notes.Count);
        foreach (var note in read.Notes) notes.Add(note.ToNote());
        return (read.Active, notes);
    }

    /// <summary>Gate on the fixed legend, then detect. Same-frame calls are cached (main task calls Read then Play).</summary>
    public RhythmRead Inspect(Frame frame)
    {
        if (_cache is not null && ReferenceEquals(_cacheFrame, frame)) return _cache;
        bool active = IsActive(frame);
        var notes = active ? Detect(frame) : [];
        var read = new RhythmRead(active, notes);
        _cacheFrame = frame;
        _cache = read;
        return read;
    }

    public List<RhythmMark> Detect(Frame frame)
    {
        if (!Valid(frame)) return [];
        if (_layout is null || _layout.Width != frame.Width || _layout.Height != frame.Height)
            _layout = FindLayout(frame);
        var layout = _layout ?? RhythmLayout.ForFrame(frame.Width, frame.Height);
        using var roi = layout.Crop(frame, 515, 475, 1900, 600);
        using var hsv = new Mat();
        Cv2.CvtColor(roi, hsv, ColorConversionCodes.BGR2HSV);
        using var gray8 = new Mat();
        Cv2.CvtColor(roi, gray8, ColorConversionCodes.BGR2GRAY);
        using var gray = new Mat();
        gray8.ConvertTo(gray, MatType.CV_32F);
        using var blur = new Mat();
        Cv2.GaussianBlur(gray, blur, new Size(0, 0), 4);
        using var high = new Mat();
        Cv2.Subtract(gray, blur, high);
        using var kernel5 = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(5, 5));
        int roiHeight = roi.Height, roiWidth = roi.Width;
        var notes = new List<RhythmMark>();

        foreach (var rule in Colors)
        {
            string color = rule.Name;
            using var mask = new Mat();
            Cv2.InRange(hsv, rule.Low, rule.High, mask);
            Cv2.MorphologyEx(mask, mask, MorphTypes.Close, kernel5);
            using var labels = new Mat();
            using var stats = new Mat();
            using var centroids = new Mat();
            int count = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centroids, PixelConnectivity.Connectivity8);
            using var bright = new Mat();
            Cv2.InRange(hsv, new Scalar(rule.Low.Val0, rule.Low.Val1, 240), rule.High, bright);
            Cv2.MorphologyEx(bright, bright, MorphTypes.Close, kernel5);
            using var brightLabels = new Mat();
            using var brightStats = new Mat();
            using var brightCentroids = new Mat();
            int brightCount = Cv2.ConnectedComponentsWithStats(bright, brightLabels, brightStats, brightCentroids,
                PixelConnectivity.Connectivity8);
            var circles = new List<Circle>();
            for (int i = 1; i < brightCount; i++)
            {
                int x = brightStats.At<int>(i, 0), y = brightStats.At<int>(i, 1);
                int w = brightStats.At<int>(i, 2), h = brightStats.At<int>(i, 3), area = brightStats.At<int>(i, 4);
                if (!(w >= 50 && w <= 80 && h >= 45 && h <= 85 && w / (double)h >= 0.8 && w / (double)h <= 1.25 &&
                      area >= 1200)) continue;
                if (OpaqueHead(hsv, rule, x + w / 2.0, y + h / 2.0)) circles.Add(new Circle(x, y, w, h));
            }

            if (!_glyphs.ContainsKey(color))
            {
                foreach (var circle in circles)
                {
                    int cx = (int)Math.Round(circle.CenterX), cy = (int)Math.Round(circle.CenterY);
                    if (!(807 < cx + 515 && cx + 515 < 1400) || cy < 24 || cy + 25 > high.Rows) continue;
                    if (NonZeroInRange(hsv, new Scalar(0, 0, 240), new Scalar(179, 30, 255),
                            circle.X, circle.Y, circle.W, circle.H) >= 80)
                    {
                        _glyphs[color] = new Mat(high, new Rect(cx - 24, cy - 24, 49, 49)).Clone();
                        break;
                    }
                }
            }
            foreach (var head in GlyphHeads(hsv, high, rule))
                if (!circles.Any(circle => Math.Abs(head.CenterX - circle.CenterX) < 20)) circles.Add(head);

            for (int i = 1; i < count; i++)
            {
                int x = stats.At<int>(i, 0), y = stats.At<int>(i, 1);
                int w = stats.At<int>(i, 2), h = stats.At<int>(i, 3), area = stats.At<int>(i, 4);
                bool isLong = w > 100;
                if (isLong && (y <= 0 || h > 105) && CoveredBody(mask, bright, circles, x, w) is { } body)
                    notes.Add(new RhythmMark(color, 548.5, body.Tail, body.CenterY, true, body.Clipped));
                int maxHeight = isLong ? 105 : 85;
                if (!(h >= 45 && h <= maxHeight && w >= 43 && area >= 1200)) continue;
                if (y <= 0) continue;
                if (y + h >= roiHeight)
                {
                    if (!isLong || y > 55 || area / (double)(w * h) < 0.50) continue;
                }
                else if (area / (double)(w * h) < 0.38) continue;
                double radius = isLong ? 33.5 : w / 2.0;
                double headX = 515 + x + radius;
                double tailX = 515 + x + w - radius;
                if (isLong)
                {
                    var following = new List<Circle>();
                    foreach (var circle in circles)
                        if (circle.X - x > 30 && circle.X + circle.W <= x + w + 2 && Math.Abs(circle.Y - y) < 15)
                            following.Add(circle);
                    foreach (var circle in following)
                    {
                        double center = 515 + circle.X + circle.W / 2.0;
                        notes.Add(new RhythmMark(color, center, center, 475 + circle.Y + circle.H / 2.0, false));
                    }
                    if (following.Count > 0)
                    {
                        int firstCx = following.Min(circle => circle.X);
                        double? fitted = TouchingTail(mask, bright, firstCx);
                        tailX = fitted ?? (515 + firstCx - 10.5);
                    }
                }
                if (!isLong || headX >= JudgeX + 220)
                {
                    if (NonZeroInRange(hsv, new Scalar(0, 0, 230), new Scalar(179, 45, 255),
                            x, y, Math.Min(w, 67), h) < 80) continue;
                }
                if (headX >= JudgeX + 220 && !OpaqueHead(hsv, rule, headX - 515, y + h / 2.0)) continue;
                if (headX >= JudgeX + 220 && circles.Any(circle => Math.Abs(headX - 515 - circle.CenterX) < 50))
                    continue;
                bool clipped = x + w >= roiWidth - 2;
                if (isLong)
                {
                    var cap = TailCap(hsv, high, rule, Math.Max(headX + 85, tailX - 180), tailX + 180);
                    if (cap is { } tailCap) tailX = tailCap.X;
                    else if (tailX > 1600) clipped = true;
                }
                notes.Add(new RhythmMark(color, headX, tailX, 475 + y + h / 2.0, isLong, clipped));
            }

            // Blue scenery can join the normal mask; opaque circular heads are recovered from the
            // bright mask and reconciled with long heads / already separated short notes.
            foreach (var circle in circles)
            {
                double headX = 515 + circle.CenterX;
                if (headX >= JudgeX + 220 &&
                    NonZeroInRange(hsv, new Scalar(0, 0, 230), new Scalar(179, 45, 255),
                        circle.X, circle.Y, circle.W, circle.H) >= 80 &&
                    ColoredHold(hsv, high, rule, circle, circles) is { } hold)
                {
                    notes.RemoveAll(item => item.Color == color && Math.Abs(item.Head - headX) < 25);
                    notes.Add(hold);
                }
                if (circle.Y <= 0 || circle.Y + circle.H >= roiHeight ||
                    notes.Any(item => item.Color == color && Math.Abs(item.Head - headX) < 25)) continue;
                if (NonZeroInRange(hsv, new Scalar(0, 0, 230), new Scalar(179, 45, 255),
                        circle.X, circle.Y, circle.W, circle.H) >= 80)
                    notes.Add(new RhythmMark(color, headX, headX, 475 + circle.CenterY, false));
            }

            // The pressed head hides in the hit effect; recover the faded tail glyph connected to the body.
            var tail = TailCap(hsv, high, rule, 650, 1800);
            if (tail is { } lastCap && !notes.Any(item => item.Color == color &&
                    ((807 <= item.Head && item.Head < lastCap.X - 75) ||
                     (item.Long && Math.Abs(item.Tail - lastCap.X) < 45))))
                notes.Add(new RhythmMark(color, 548.5, lastCap.X, lastCap.Y, true));
        }
        return notes.Where(note => note.Head <= 1500).OrderBy(note => note.Head).ToList();
    }

    /// <summary>Downsampled track band ([::4, ::4] of normalized x 515..1500, y 475..600).</summary>
    public Mat TrackBand(Frame frame)
    {
        if (!Valid(frame)) return new Mat();
        var layout = _layout ?? RhythmLayout.ForFrame(frame.Width, frame.Height);
        using var crop = layout.Crop(frame, 515, 475, 1500, 600);
        int rows = (crop.Rows + 3) / 4, cols = (crop.Cols + 3) / 4;
        var band = new Mat(rows, cols, MatType.CV_8UC3);
        for (int row = 0; row < rows; row++)
            for (int col = 0; col < cols; col++)
                band.Set(row, col, crop.At<Vec3b>(row * 4, col * 4));
        return band;
    }

    /// <summary>Contiguous RGB bytes of the track band, for frame-change comparison.</summary>
    public byte[] BandBytes(Frame frame)
    {
        using var band = TrackBand(frame);
        if (band.Empty()) return [];
        int rows = band.Rows;
        int rowBytes = band.Cols * 3;
        var bytes = new byte[rowBytes * rows];
        if (band.IsContinuous()) Marshal.Copy(band.Data, bytes, 0, bytes.Length);
        else
            for (int row = 0; row < rows; row++)
                Marshal.Copy(band.Ptr(row), bytes, row * rowBytes, rowBytes);
        return bytes;
    }

    private RhythmLayout? FindLayout(Frame frame)
    {
        int height = frame.Height, width = frame.Width;
        var baseLayout = RhythmLayout.ForFrame(width, height);
        var centers = new (double X, double Y)[LegendY.Length];
        for (int i = 0; i < LegendY.Length; i++)
            centers[i] = (width - 60 * baseLayout.Scale, baseLayout.YOffset + LegendY[i] * baseLayout.Scale);
        var baseline = baseLayout with { Legend = centers };
        if (LegendVisible(frame, baseline)) return baseline;

        int x0 = (int)Math.Round(width * 0.65), y0 = (int)Math.Round(height * 0.35);
        int y1 = (int)Math.Round(height * 0.88);
        double resize = Math.Min(1.0, 1080.0 / height);
        using var view = frame.View();
        using var sliceView = new Mat(view, new Rect(x0, y0, width - x0, y1 - y0));
        using var sliceBgr = new Mat();
        Cv2.CvtColor(sliceView, sliceBgr, ColorConversionCodes.BGRA2BGR);
        using var strip = new Mat();
        Cv2.Resize(sliceBgr, strip, new Size(), resize, resize, InterpolationFlags.Linear);
        using var hsv = new Mat();
        Cv2.CvtColor(strip, hsv, ColorConversionCodes.BGR2HSV);
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        var candidates = new Dictionary<string, List<(double X, double Y, double Radius)>>();

        foreach (var rule in Colors)
        {
            using var mask = new Mat();
            Cv2.InRange(hsv, rule.Low, rule.High, mask);
            Cv2.MorphologyEx(mask, mask, MorphTypes.Close, kernel);
            Cv2.FindContours(mask, out Point[][] contours, out _, RetrievalModes.External,
                ContourApproximationModes.ApproxSimple);
            var found = new List<(double X, double Y, double Radius)>();
            foreach (var contour in contours)
            {
                Rect box = Cv2.BoundingRect(contour);
                int w = box.Width, h = box.Height;
                if (!(w >= 5 && w <= 48 && h >= 5 && h <= 48 &&
                      w / (double)h >= 0.65 && w / (double)h <= 1.5)) continue;
                if (Cv2.ContourArea(contour) / (double)(w * h) < 0.35) continue;
                if (NonZeroInRange(hsv, WhiteLegendLow, WhiteLegendHigh, box.X, box.Y, w, h) /
                    (double)(w * h) < 0.025) continue;
                Cv2.MinEnclosingCircle(contour, out Point2f center, out float radius);
                found.Add((center.X, center.Y, radius));
            }
            candidates[rule.Name] = found;
        }

        var layouts = new List<(double Error, RhythmLayout Layout)>();
        // Background/hit effects can glue one legend icon; locate from any pair and still verify all three.
        for (int i = 0; i < Colors.Length; i++)
            for (int j = i + 1; j < Colors.Length; j++)
                foreach (var first in candidates[Colors[i].Name])
                    foreach (var second in candidates[Colors[j].Name])
                    {
                        double radius = (first.Radius + second.Radius) / 2.0;
                        double gap = (second.Y - first.Y) / (j - i);
                        if (!(radius * 2 < gap && gap < radius * 3.8)) continue;
                        if (Math.Abs(first.X - second.X) > radius * 0.4 ||
                            Math.Abs(first.Radius - second.Radius) > radius * 0.3) continue;
                        double scale = gap / resize / 48.0;
                        double cx = (first.X + second.X) / 2.0 / resize + x0;
                        double yOffset = first.Y / resize + y0 - LegendY[i] * scale;
                        var legend = new (double X, double Y)[LegendY.Length];
                        for (int k = 0; k < LegendY.Length; k++)
                            legend[k] = (cx, yOffset + LegendY[k] * scale);
                        var layout = new RhythmLayout(width, height, scale, (width - 1920 * scale) / 2.0,
                            yOffset, legend);
                        if (LegendVisible(frame, layout))
                            layouts.Add((Math.Abs(first.X - second.X) / radius +
                                         Math.Abs(first.Radius - second.Radius) / radius, layout));
                    }
        if (layouts.Count == 0) return null;
        var best = layouts[0];
        for (int i = 1; i < layouts.Count; i++)
            if (layouts[i].Error < best.Error) best = layouts[i];
        return best.Layout;
    }

    private static bool LegendVisible(Frame frame, RhythmLayout layout)
    {
        if (layout.Legend.Count != Colors.Length) return false;
        int radius = Math.Max(2, (int)Math.Round(14 * layout.Scale));
        using var view = frame.View();
        for (int i = 0; i < Colors.Length; i++)
        {
            var (cx, cy) = layout.Legend[i];
            int x = (int)Math.Round(cx), y = (int)Math.Round(cy);
            if (!(radius <= x && x < frame.Width - radius && radius <= y && y < frame.Height - radius)) return false;
            using var roi = new Mat(view, new Rect(x - radius, y - radius, radius * 2, radius * 2));
            using var bgr = new Mat();
            Cv2.CvtColor(roi, bgr, ColorConversionCodes.BGRA2BGR);
            using var small = new Mat();
            Cv2.Resize(bgr, small, new Size(28, 28));
            using var hsv = new Mat();
            Cv2.CvtColor(small, hsv, ColorConversionCodes.BGR2HSV);
            using var mask = new Mat();
            Cv2.InRange(hsv, Colors[i].Low, Colors[i].High, mask);
            using var white = new Mat();
            Cv2.InRange(hsv, WhiteLegendLow, WhiteLegendHigh, white);
            if (Cv2.CountNonZero(mask) / 784.0 < 0.30 || Cv2.CountNonZero(white) / 784.0 < 0.025)
                return false;
        }
        return true;
    }

    private static bool OpaqueHead(Mat hsv, ColorRule rule, double cx, double cy)
    {
        int ix = (int)Math.Round(cx), iy = (int)Math.Round(cy);
        int x1 = Math.Max(0, ix - 30), x2 = Math.Min(hsv.Width, ix + 31);
        int y1 = Math.Max(0, iy - 30), y2 = Math.Min(hsv.Height, iy + 31);
        if (x2 <= x1 || y2 <= y1) return false;
        using var patch = new Mat(hsv, new Rect(x1, y1, x2 - x1, y2 - y1));
        using var white = new Mat();
        Cv2.InRange(patch, WhiteHeadLow, WhiteHeadHigh, white);
        if (Cv2.CountNonZero(white) < 120) return false;
        using var colored = new Mat();
        Cv2.InRange(patch, new Scalar(rule.Low.Val0, 45, 200), rule.High, colored);
        int coloredCount = Cv2.CountNonZero(colored);
        if (coloredCount < 300) return false;
        var saturation = new int[coloredCount];
        int at = 0;
        int patchRows = patch.Rows, patchCols = patch.Cols;
        for (int row = 0; row < patchRows; row++)
            for (int col = 0; col < patchCols; col++)
                if (colored.At<byte>(row, col) != 0)
                    saturation[at++] = patch.At<Vec3b>(row, col).Item1;
        Array.Sort(saturation);
        double position = 0.9 * (at - 1);
        int lower = (int)Math.Floor(position), upper = (int)Math.Ceiling(position);
        double quantile = saturation[lower] + (saturation[upper] - saturation[lower]) * (position - lower);
        return quantile >= rule.Saturation;
    }

    private static bool DimBlueBody(Mat strip)
    {
        using var blue = new Mat();
        Cv2.InRange(strip, new Scalar(95, 120, 150), Colors[0].High, blue);
        if (Cv2.CountNonZero(blue) < 0.90 * strip.Rows * strip.Cols) return false;
        int rows = Math.Min(10, strip.Rows);
        int bottom = strip.Rows - rows;
        if (rows <= 0 || bottom < 0) return false;
        int hits = 0, total = 0;
        int cols = strip.Cols;
        for (int row = 0; row < rows; row++)
            for (int col = 0; col < cols; col++)
            {
                var top = strip.At<Vec3b>(row, col);
                var low = strip.At<Vec3b>(bottom + row, col);
                if (top.Item2 < 180 && top.Item0 >= low.Item0 + 3) hits++;
                total++;
            }
        return total > 0 && hits / (double)total >= 0.30;
    }

    private RhythmMark? ColoredHold(Mat hsv, Mat high, ColorRule rule, Circle circle, List<Circle> circles)
    {
        int x = circle.X, y = circle.Y, w = circle.W, h = circle.H;
        int center = y + h / 2;
        int start = x + w - 5;
        int stop = Math.Min(start + 160, hsv.Width);
        if (stop - start < 120) return null;
        using var mask = new Mat();
        Cv2.InRange(hsv, new Scalar(rule.Low.Val0, 25, 180), rule.High, mask);
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(5, 5));
        Cv2.MorphologyEx(mask, mask, MorphTypes.Close, kernel);
        int bandTop = Math.Max(0, center - 20), bandBottom = Math.Min(hsv.Height, center + 20);
        int bandWidth = stop - start, bandHeight = bandBottom - bandTop;
        if (bandWidth <= 0 || bandHeight <= 0) return null;
        int support;
        using (var bandMask = new Mat(mask, new Rect(start, bandTop, bandWidth, bandHeight)))
            support = Cv2.CountNonZero(bandMask);
        bool dimBlue = false;
        if (rule.Name == "blue")
        {
            using var band = new Mat(hsv, new Rect(start, bandTop, bandWidth, bandHeight));
            dimBlue = DimBlueBody(band);
        }
        if (support / (double)(bandWidth * bandHeight) < 0.50 && !dimBlue) return null;

        int top = Math.Max(0, y - 5), bottom = Math.Min(hsv.Height, y + h + 5);
        using var strip = new Mat(mask, new Rect(0, top, mask.Width, bottom - top));
        using var labels = new Mat();
        using var stats = new Mat();
        using var centroids = new Mat();
        int labelCount = Cv2.ConnectedComponentsWithStats(strip, labels, stats, centroids,
            PixelConnectivity.Connectivity8);
        int ly0 = Math.Max(0, y - top), ly1 = Math.Min(labels.Rows, y - top + h);
        int lx0 = x, lx1 = Math.Min(labels.Cols, x + w);
        if (ly1 <= ly0 || lx1 <= lx0) return null;
        var counts = new int[Math.Max(1, labelCount)];
        int maxLabelSeen = 0;
        for (int row = ly0; row < ly1; row++)
            for (int col = lx0; col < lx1; col++)
            {
                int label = labels.At<int>(row, col);
                if (label >= 0 && label < counts.Length)
                {
                    counts[label]++;
                    if (label > maxLabelSeen) maxLabelSeen = label;
                }
            }
        if (labelCount <= 1 || maxLabelSeen == 0) return null;
        int bestLabel = -1;
        for (int label = 1; label <= maxLabelSeen; label++)
            if (bestLabel < 0 || counts[label] > counts[bestLabel]) bestLabel = label;
        if (bestLabel < 0) return null;
        int bx = stats.At<int>(bestLabel, 0), bw = stats.At<int>(bestLabel, 2);
        int bh = stats.At<int>(bestLabel, 3), area = stats.At<int>(bestLabel, 4);
        if (bx > x || bx + bw < stop || (area / (double)(bw * bh) < 0.50 && !dimBlue)) return null;
        double tail = 515 + bx + bw - 33.5;
        var cap = TailCap(hsv, high, rule, Math.Max(515 + circle.CenterX + 85, tail - 180), tail + 180);
        if (cap is null && circles.Any(c => 25 < c.CenterX - circle.CenterX && c.CenterX - circle.CenterX < 230))
            return null;
        return new RhythmMark(rule.Name, 515 + circle.CenterX, cap?.X ?? tail, 475 + center, true, cap is null);
    }

    private (double X, double Y)? TailCap(Mat hsv, Mat high, ColorRule rule, double left, double right)
    {
        if (!_glyphs.TryGetValue(rule.Name, out var template)) return null;
        int start = Math.Max(0, (int)Math.Round(left - 515 - 24));
        int stop = Math.Min(hsv.Width, (int)Math.Round(right - 515 + 25));
        if (stop - start < 49) return null;
        if (high.Height < template.Height || stop - start < template.Width) return null;
        using var region = new Mat(high, new Rect(start, 0, stop - start, high.Height));
        using var scores = new Mat();
        Cv2.MatchTemplate(region, template, scores, TemplateMatchModes.CCoeffNormed);
        for (int attempt = 0; attempt < 8; attempt++)
        {
            Cv2.MinMaxLoc(scores, out _, out double score, out _, out Point at);
            if (score < 0.54) break;
            int cx = at.X + start + 24, cy = at.Y + 24;
            int white = NonZeroInRange(hsv, new Scalar(0, 0, 245), new Scalar(179, 30, 255),
                cx - 30, Math.Max(0, cy - 27), 61, Math.Min(hsv.Height, cy + 28) - Math.Max(0, cy - 27));
            int beamX1 = Math.Max(0, cx - 100), beamX2 = Math.Min(hsv.Width, Math.Max(0, cx - 38));
            int beamY1 = Math.Max(0, cy - 15), beamY2 = Math.Min(hsv.Height, cy + 16);
            if (white < 160 && beamX2 > beamX1 && beamY2 > beamY1)
            {
                using var beam = new Mat(hsv, new Rect(beamX1, beamY1, beamX2 - beamX1, beamY2 - beamY1));
                using var safe = new Mat();
                Cv2.InRange(beam, new Scalar(rule.Low.Val0, 20, 140), rule.High, safe);
                if (Cv2.CountNonZero(safe) / (double)((beamX2 - beamX1) * (beamY2 - beamY1)) > 0.50)
                    return (cx + 515, cy + 475);
            }
            int sx1 = Math.Max(0, at.X - 25), sx2 = Math.Min(scores.Width, at.X + 26);
            int sy1 = Math.Max(0, at.Y - 20), sy2 = Math.Min(scores.Height, at.Y + 21);
            for (int row = sy1; row < sy2; row++)
                for (int col = sx1; col < sx2; col++) scores.Set(row, col, 0f);
        }
        return null;
    }

    private List<Circle> GlyphHeads(Mat hsv, Mat high, ColorRule rule)
    {
        var heads = new List<Circle>();
        if (!_glyphs.TryGetValue(rule.Name, out var template)) return heads;
        if (high.Width < template.Width || high.Height < template.Height) return heads;
        using var scores = new Mat();
        Cv2.MatchTemplate(high, template, scores, TemplateMatchModes.CCoeffNormed);
        for (int attempt = 0; attempt < 12; attempt++)
        {
            Cv2.MinMaxLoc(scores, out _, out double score, out _, out Point at);
            if (score < 0.58) break;
            int cx = at.X + 24, cy = at.Y + 24;
            if (807 < cx + 515 && cx + 515 < 1500 && 33 <= cy && cy < high.Height - 33)
            {
                using var patch = new Mat(hsv, new Rect(cx - 27, cy - 27, 55, 55));
                using var white = new Mat();
                Cv2.InRange(patch, new Scalar(0, 0, 245), new Scalar(179, 30, 255), white);
                using var colored = new Mat();
                Cv2.InRange(patch, new Scalar(rule.Low.Val0, rule.Low.Val1, 180), rule.High, colored);
                if (Cv2.CountNonZero(white) >= 160 && Cv2.CountNonZero(colored) / (55.0 * 55.0) > 0.25 &&
                    OpaqueHead(hsv, rule, cx, cy))
                    heads.Add(new Circle(cx - 33, cy - 33, 67, 67));
            }
            int sx1 = Math.Max(0, at.X - 25), sx2 = Math.Min(scores.Width, at.X + 26);
            int sy1 = Math.Max(0, at.Y - 20), sy2 = Math.Min(scores.Height, at.Y + 21);
            for (int row = sy1; row < sy2; row++)
                for (int col = sx1; col < sx2; col++) scores.Set(row, col, 0f);
        }
        return heads;
    }

    private static double? TouchingTail(Mat mask, Mat bright, int left)
    {
        if (left < 80) return null;
        int height = mask.Rows, width = mask.Cols;
        var top = new int[width];
        var brightTop = new int[width];
        Array.Fill(top, height);
        Array.Fill(brightTop, height);
        for (int row = 0; row < height; row++)
            for (int col = 0; col < width; col++)
            {
                if (top[col] == height && mask.At<byte>(row, col) != 0) top[col] = row;
                if (brightTop[col] == height && bright.At<byte>(row, col) != 0) brightTop[col] = row;
            }
        int colStart = left - 45, colStop = Math.Min(left + 13, width);
        int baseStart = Math.Max(0, left - 80), baseStop = Math.Min(width, left - 45);
        if (colStop <= colStart || baseStop <= baseStart) return null;
        var baseValues = new int[baseStop - baseStart];
        Array.Copy(top, baseStart, baseValues, 0, baseValues.Length);
        Array.Sort(baseValues);
        double baseline = baseValues.Length % 2 == 1
            ? baseValues[baseValues.Length / 2]
            : (baseValues[baseValues.Length / 2 - 1] + baseValues[baseValues.Length / 2]) / 2.0;
        double bestError = double.PositiveInfinity;
        int best = -1;
        for (int index = 0; index < 120; index++)
        {
            double tail = left - 45 + 0.5 * index;
            double total = 0;
            for (int col = colStart; col < colStop; col++)
            {
                double dx = Math.Max(col - tail, 0);
                double curve = baseline + 33.5 - Math.Sqrt(Math.Max(33.5 * 33.5 - dx * dx, 0));
                if (dx > 33.5) curve = height;
                double prediction = Math.Min(curve, brightTop[col]);
                total += Math.Min(Math.Abs(prediction - top[col]), 8);
            }
            double error = total / (colStop - colStart);
            if (error < bestError)
            {
                bestError = error;
                best = index;
            }
        }
        return best >= 0 && bestError < 2.5 ? 515 + (left - 45 + 0.5 * best) : null;
    }

    private static (double Tail, double CenterY, bool Clipped)? CoveredBody(
        Mat mask, Mat bright, List<Circle> circles, int x, int width)
    {
        if (x > 100 || width < 220) return null;
        int start = x + Math.Min(360, width - 110);
        int sliceStop = Math.Min(mask.Width, x + width);
        if (sliceStop <= start) return null;
        using var slice = new Mat(mask, new Rect(start, 0, sliceStop - start, mask.Height));
        using var labels = new Mat();
        using var stats = new Mat();
        using var centroids = new Mat();
        int count = Cv2.ConnectedComponentsWithStats(slice, labels, stats, centroids,
            PixelConnectivity.Connectivity8);
        for (int i = 1; i < count; i++)
        {
            int bx = stats.At<int>(i, 0), y = stats.At<int>(i, 1);
            int w = stats.At<int>(i, 2), h = stats.At<int>(i, 3), area = stats.At<int>(i, 4);
            if (bx > 2 || w < 110 || h < 45 || h > 105 || y <= 0 || area / (double)(w * h) < 0.50) continue;
            double tail = 515 + start + bx + w - 33.5;
            var following = new List<int>();
            foreach (var circle in circles)
                if (circle.X > start + 30 && circle.X + circle.W <= x + width + 2 &&
                    Math.Abs(circle.Y - y) < 15) following.Add(circle.X);
            if (following.Count > 0)
            {
                int first = following.Min();
                tail = TouchingTail(mask, bright, first) ?? (515 + first - 10.5);
            }
            return (tail, 475 + y + h / 2.0, start + bx + w >= mask.Width - 2);
        }
        return null;
    }

    private static int NonZeroInRange(Mat input, Scalar low, Scalar high, int x, int y, int w, int h)
    {
        int x1 = Math.Max(0, x), y1 = Math.Max(0, y);
        int x2 = Math.Min(input.Width, x + w), y2 = Math.Min(input.Height, y + h);
        if (x2 <= x1 || y2 <= y1) return 0;
        using var patch = new Mat(input, new Rect(x1, y1, x2 - x1, y2 - y1));
        using var mask = new Mat();
        Cv2.InRange(patch, low, high, mask);
        return Cv2.CountNonZero(mask);
    }

    private static bool Valid(Frame? frame) =>
        frame is not null && frame.Width >= 120 && frame.Height >= 120;

    public void Dispose()
    {
        foreach (var glyph in _glyphs.Values) glyph.Dispose();
        _glyphs.Clear();
    }

    private readonly record struct Circle(int X, int Y, int W, int H)
    {
        public double CenterX => X + W / 2.0;
        public double CenterY => Y + H / 2.0;
    }

    private sealed record ColorRule(string Name, Scalar Low, Scalar High, double Saturation);
}
