using System.Runtime.InteropServices;
using Apap.Core;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Minigames;

public sealed class KiboBoard
{
    public Dictionary<(int Col, int Row), int> Cells { get; } = [];
    public Dictionary<(int Col, int Row), PixelRect> Boxes { get; } = [];
    public Dictionary<(int Col, int Row), double> Scores { get; } = [];
    public (int Col, int Row)? Selected { get; set; }
    public int Cols { get; set; } = 10;
    public int Rows { get; set; } = 8;
    public int Col0 { get; init; }
    public int Row0 { get; init; }
    public int ReferenceHeight { get; init; }
    public Rect? Panel { get; init; }
    public int Count => Cells.Count;
    public int UnknownCount => Cells.Values.Count(v => v < 0);

    public (int LoX, int LoY, int HiX, int HiY) Bounds(int padding = 1)
    {
        if (Cells.Count == 0) return (0, 0, 0, 0);
        if (Panel != null) return (-padding, -padding, Cols - 1 + padding, Rows - 1 + padding);
        return (Cells.Keys.Min(p => p.Col) - padding, Cells.Keys.Min(p => p.Row) - padding,
            Cells.Keys.Max(p => p.Col) + padding, Cells.Keys.Max(p => p.Row) + padding);
    }
}

public sealed class KiboPairVision : IDisposable
{
    private const int TemplateSize = 48;
    private const double Threshold = 0.55, Margin = 0.04, MergeThreshold = 0.30;
    private const int Search = 2;
    // 认不准时再在格心周围扫几像素取最高分（原 ok-ap KiboPairDetector 的 SWEEP_*）。
    private const int SweepRadius = 2, SweepBudget = 12;
    private const double SweepTrigger = 0.12, SweepGain = 0.06;
    private readonly List<(int Label, Mat Detail)> _templates = [];
    private readonly List<Mat> _owned = [];
    private readonly Dictionary<(int Col, int Row), (byte[] Pixels, int Label, double Score)> _lastIcons = [];
    private int _sweepLeft;

    public KiboPairVision(string assetDirectory)
    {
        var raw = new List<Mat>();
        IEnumerable<string> files = Directory.Exists(assetDirectory)
            ? Directory.EnumerateFiles(assetDirectory, "type_*.png").OrderBy(p => p, StringComparer.Ordinal)
            : Enumerable.Empty<string>();
        foreach (string path in files)
        {
            using var image = Cv2.ImRead(path, ImreadModes.Grayscale);
            if (image.Empty()) continue;
            if (image.Width != TemplateSize || image.Height != TemplateSize)
                Cv2.Resize(image, image, new Size(TemplateSize, TemplateSize), 0, 0, InterpolationFlags.Lanczos4);
            raw.Add(MinigameVision.Detail(image, 2));
        }
        if (raw.Count == 0)
            throw new DataError("minigame.templatesMissing");
        var groups = new List<(List<Mat> Samples, Mat Mean)>();
        foreach (var detail in raw)
        {
            (List<Mat> Samples, Mat Mean)? target = null;
            foreach (var group in groups)
                if (MinigameVision.MatchMax(detail, group.Mean) >= MergeThreshold) { target = group; break; }
            if (target == null)
                groups.Add(([detail], detail.Clone()));
            else
            {
                target.Value.Samples.Add(detail);
                var sum = new Mat(detail.Size(), MatType.CV_32FC1, Scalar.All(0));
                foreach (var sample in target.Value.Samples) sum += sample;
                sum /= target.Value.Samples.Count;
                for (int i = 0; i < groups.Count; i++)
                    if (ReferenceEquals(groups[i].Samples, target.Value.Samples))
                    {
                        groups[i].Mean.Dispose();
                        groups[i] = (target.Value.Samples, sum);
                        break;
                    }
            }
        }
        for (int label = 0; label < groups.Count; label++)
        {
            _owned.Add(groups[label].Mean);
            foreach (var sample in groups[label].Samples)
            {
                _owned.Add(sample);
                _templates.Add((label, sample));
            }
        }
        raw.Clear();
    }

    public Pixel? ResetButton(Frame frame)
    {
        using var bgr = MinigameVision.Bgr(frame);
        return ResetButton(bgr);
    }

    public static Pixel? ResetButton(Mat bgr)
    {
        int w = bgr.Width, h = bgr.Height;
        double scale = h / 1080d;
        int cx = w / 2 + (int)Math.Round(614 * scale), cy = (int)Math.Round(535 * scale);
        int radius = (int)Math.Round(50 * scale);
        if (cx + radius > w || radius < 5) return null;
        var crop = new Mat(bgr, new Rect(cx - radius, cy - radius, radius * 2, radius * 2));
        using var hsv = new Mat();
        Cv2.CvtColor(crop, hsv, ColorConversionCodes.BGR2HSV);
        using var teal = new Mat();
        Cv2.InRange(hsv, new Scalar(65, 65, 135), new Scalar(98, 195, 255), teal);
        using var points = new Mat();
        Cv2.FindNonZero(teal, points);
        if (points.Empty()) return null;
        double fill = Cv2.CountNonZero(teal) / (double)teal.Total();
        if (!(fill > 0.25 && fill < 0.65)) return null;
        Rect box = Cv2.BoundingRect(points);
        if (!(box.Width > 1.35 * radius && box.Width < 1.8 * radius &&
              box.Height > 1.35 * radius && box.Height < 2 * radius)) return null;
        using var white = new Mat();
        Cv2.InRange(new Mat(hsv, box), new Scalar(0, 0, 225), new Scalar(179, 60, 255), white);
        double whiteFill = Cv2.CountNonZero(white) / (double)white.Total();
        if (!(whiteFill > 0.10 && whiteFill < 0.45)) return null;
        int half = (int)Math.Round(120 * scale);
        var timer = new Mat(bgr, new Rect(w / 2 - half, (int)Math.Round(132 * scale),
            half * 2, (int)Math.Round(165 * scale) - (int)Math.Round(132 * scale)));
        using var timerHsv = new Mat();
        Cv2.CvtColor(timer, timerHsv, ColorConversionCodes.BGR2HSV);
        using var whiteTimer = new Mat();
        Cv2.InRange(timerHsv, new Scalar(0, 0, 218), new Scalar(179, 65, 255), whiteTimer);
        if (Cv2.CountNonZero(whiteTimer) < 0.12 * timerHsv.Total()) return null;
        return new Pixel(cx - radius + box.X + box.Width / 2, cy - radius + box.Y + box.Height / 2);
    }

    public KiboBoard? Read(Frame frame)
    {
        using var bgr = MinigameVision.Bgr(frame);
        return Read(bgr);
    }

    public KiboBoard? Read(Mat bgr)
    {
        using var normalized = Math.Abs(bgr.Width - 1920) <= 8 ? bgr.Clone() : ResizeToWidth(bgr, 1920);
        _sweepLeft = SweepBudget;
        using var hsv = new Mat();
        Cv2.CvtColor(normalized, hsv, ColorConversionCodes.BGR2HSV);
        using var mask = CardMask(hsv);
        using var panelMask = PanelMask(normalized);
        Rect? panel = FindPanel(panelMask, normalized.Size());
        if (panel != null)
        {
            double pitch = 0.0838667 * panel.Value.Width;
            double ox = panel.Value.X + 0.1226 * panel.Value.Width;
            double oy = panel.Value.Y + panel.Value.Height - 8.69 * pitch;
            var board = ReadGrid(normalized, hsv, mask, ox, oy, pitch, pitch, panel);
            return ShiftRetry(normalized, hsv, mask, board, ox, oy, pitch, panel);
        }
        return ReadByCards(normalized, hsv, mask);
    }

    private static Mat ResizeToWidth(Mat bgr, int width)
    {
        int height = Math.Max(1, (int)Math.Round(bgr.Height * width / (double)bgr.Width));
        var result = new Mat();
        Cv2.Resize(bgr, result, new Size(width, height), 0, 0,
            bgr.Width > width ? InterpolationFlags.Area : InterpolationFlags.Cubic);
        return result;
    }

    private static Mat CardMask(Mat hsv)
    {
        Cv2.Split(hsv, out Mat[] parts);
        using var v = parts[2]; using var s = parts[1];
        using var bright = new Mat(); using var pale = new Mat();
        Cv2.Threshold(v, bright, 195, 255, ThresholdTypes.Binary);
        Cv2.Threshold(s, pale, 70, 255, ThresholdTypes.BinaryInv);
        var mask = new Mat();
        Cv2.BitwiseAnd(bright, pale, mask);
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        Cv2.MorphologyEx(mask, mask, MorphTypes.Open, kernel);
        return mask;
    }

    private static Mat PanelMask(Mat bgr)
    {
        Cv2.Split(bgr, out Mat[] parts);
        using var b = parts[0]; using var g = parts[1]; using var r = parts[2];
        using var gb = new Mat(); using var rg = new Mat(); using var rMax = new Mat(); using var gMax = new Mat(); using var bMax = new Mat();
        Cv2.Subtract(g, b, gb); Cv2.Threshold(gb, gb, 30, 255, ThresholdTypes.Binary);
        Cv2.Subtract(r, g, rg); Cv2.Threshold(rg, rg, 15, 255, ThresholdTypes.Binary);
        Cv2.InRange(r, Scalar.All(0), Scalar.All(234), rMax);
        Cv2.InRange(g, Scalar.All(0), Scalar.All(214), gMax);
        Cv2.InRange(b, Scalar.All(0), Scalar.All(189), bMax);
        var mask = new Mat();
        Cv2.BitwiseAnd(gb, rg, mask);
        Cv2.BitwiseAnd(mask, rMax, mask); Cv2.BitwiseAnd(mask, gMax, mask); Cv2.BitwiseAnd(mask, bMax, mask);
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(5, 5));
        Cv2.MorphologyEx(mask, mask, MorphTypes.Close, kernel);
        return mask;
    }

    private static Rect? FindPanel(Mat mask, Size size)
    {
        using var labels = new Mat(); using var stats = new Mat(); using var centres = new Mat();
        int count = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centres, PixelConnectivity.Connectivity4);
        Rect? best = null; int bestArea = 0;
        for (int i = 1; i < count; i++)
        {
            int x = stats.At<int>(i, 0), y = stats.At<int>(i, 1), w = stats.At<int>(i, 2), h = stats.At<int>(i, 3), area = stats.At<int>(i, 4);
            if (area < 0.15 * size.Width * size.Height || w / (double)Math.Max(h, 1) is < 0.9 or > 1.8) continue;
            if (area > bestArea) { best = new Rect(x, y, w, h); bestArea = area; }
        }
        return best;
    }

    /// <summary>格点几乎全靠底板推；底板顶边被计时条吃掉或底边被遮挡时整盘会偏几像素，扫一遍最好的偏移。</summary>
    private KiboBoard ShiftRetry(Mat bgr, Mat hsv, Mat mask, KiboBoard board, double ox, double oy,
        double pitch, Rect? panel)
    {
        if (board.Count < 2) return board;
        int unknown = board.UnknownCount;
        if (unknown <= Math.Max(1, (int)(0.5 * board.Count))) return board;
        var best = board;
        int bestScore = board.Count - unknown;
        foreach (var (dx, dy) in new[] { (0, -3), (0, 3), (-3, 0), (3, 0), (0, -6), (0, 6) })
        {
            var candidate = ReadGrid(bgr, hsv, mask, ox + dx, oy + dy, pitch, pitch, panel);
            int score = candidate.Count - candidate.UnknownCount;
            if (score > bestScore) { best = candidate; bestScore = score; }
        }
        return best;
    }

    private KiboBoard ReadGrid(Mat bgr, Mat hsv, Mat mask, double ox, double oy, double px, double py, Rect? panel)
    {
        var board = new KiboBoard { Panel = panel, Cols = 10, Rows = 8, ReferenceHeight = bgr.Height };
        int card = Math.Max(8, (int)Math.Round(0.90 * Math.Min(px, py)));
        int icon = (int)Math.Round(0.56 * Math.Min(px, py));
        var icons = new Dictionary<(int Col, int Row), (byte[] Pixels, int Label, double Score)>();
        for (int col = 0; col < board.Cols; col++)
        for (int row = 0; row < board.Rows; row++)
        {
            int cx = (int)Math.Round(ox + col * px), cy = (int)Math.Round(oy + row * py);
            int x = (int)Math.Round(cx - card / 2d), y = (int)Math.Round(cy - card / 2d);
            if (x < 0 || y < 0 || x + card > bgr.Width || y + card > bgr.Height) continue;
            using var region = new Mat(mask, new Rect(x, y, card, card));
            double occupy = Cv2.Mean(region).Val0 / 255d;
            if (occupy < 0.35)
            {
                using var cardHsv = new Mat(hsv, new Rect(x, y, card, card));
                using var green = new Mat();
                Cv2.InRange(cardHsv, new Scalar(65, 70, 160), new Scalar(92, 180, 255), green);
                if (Cv2.CountNonZero(green) < region.Total() * 0.35) continue;
                board.Selected = (col, row);
            }
            var box = new PixelRect(x, y, card, card);
            board.Cells[(col, row)] = -1;
            board.Boxes[(col, row)] = box;
            byte[] pixels = CardPixels(bgr, box);
            int label; double score;
            if (_lastIcons.TryGetValue((col, row), out var cached) && cached.Pixels.AsSpan().SequenceEqual(pixels))
            {
                label = cached.Label; score = cached.Score;
            }
            else
            {
                (label, score) = Classify(bgr, box, icon);
            }
            if (label >= 0) icons[(col, row)] = (pixels, label, score);
            board.Cells[(col, row)] = label;
            board.Scores[(col, row)] = score;
        }
        _lastIcons.Clear();
        foreach (var pair in icons) _lastIcons[pair.Key] = pair.Value;
        return board;
    }

    private static byte[] CardPixels(Mat bgr, PixelRect box)
    {
        using var region = new Mat(bgr, new Rect(box.X, box.Y, box.Width, box.Height));
        using var copy = region.Clone();
        var pixels = new byte[copy.Rows * copy.Cols * copy.Channels()];
        Marshal.Copy(copy.Data, pixels, 0, pixels.Length);
        return pixels;
    }

    private KiboBoard? ReadByCards(Mat bgr, Mat hsv, Mat mask)
    {
        using var labels = new Mat(); using var stats = new Mat(); using var centres = new Mat();
        int count = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centres, PixelConnectivity.Connectivity4);
        var boxes = new List<PixelRect>();
        double min = 0.025 * bgr.Width, max = 0.075 * bgr.Width;
        for (int i = 1; i < count; i++)
        {
            int x = stats.At<int>(i, 0), y = stats.At<int>(i, 1), w = stats.At<int>(i, 2), h = stats.At<int>(i, 3), area = stats.At<int>(i, 4);
            if (w < min || w > max || h < min || h > max || w / (double)Math.Max(h, 1) is < 0.75 or > 1.3) continue;
            if (area < 0.35 * w * h) continue;
            boxes.Add(new PixelRect(x, y, w, h));
        }
        if (boxes.Count < 6) return null;
        var sorted = boxes.OrderBy(b => b.Width).ToArray();
        int medianW = sorted[sorted.Length / 2].Width;
        var sortedH = boxes.OrderBy(b => b.Height).ToArray();
        int medianH = sortedH[sortedH.Length / 2].Height;
        boxes = boxes.Where(b => Math.Abs(b.Width - medianW) <= 0.18 * medianW &&
            Math.Abs(b.Height - medianH) <= 0.18 * medianH).ToList();
        if (boxes.Count < 6) return null;
        int card = (int)Math.Round((double)boxes.Select(b => Math.Max(b.Width, b.Height)).OrderBy(v => v).ElementAt(boxes.Count / 2));
        var xs = boxes.Select(b => b.X + b.Width / 2d).ToArray();
        var ys = boxes.Select(b => b.Y + b.Height / 2d).ToArray();
        if (FitAxis(xs, card) is not var (phaseX, pitchX) || FitAxis(ys, card) is not var (phaseY, pitchY)) return null;
        int icon = (int)Math.Round(0.56 * Math.Min(pitchX, pitchY));
        var board = new KiboBoard { ReferenceHeight = bgr.Height };
        foreach (var box in boxes)
        {
            int col = (int)Math.Round((box.X + box.Width / 2d - phaseX) / pitchX);
            int row = (int)Math.Round((box.Y + box.Height / 2d - phaseY) / pitchY);
            board.Cells[(col, row)] = -1; board.Boxes[(col, row)] = box;
            var (label, _) = Classify(bgr, box, icon);
            board.Cells[(col, row)] = label;
        }
        board.Cols = board.Cells.Keys.Max(p => p.Col) + 1;
        board.Rows = board.Cells.Keys.Max(p => p.Row) + 1;
        return board;
    }

    private static (double Phase, double Pitch)? FitAxis(double[] centers, int size)
    {
        var sorted = centers.OrderBy(v => v).ToArray();
        var groups = new List<List<double>>();
        foreach (double value in sorted)
            if (groups.Count > 0 && value - groups[^1][^1] < 0.5 * size) groups[^1].Add(value);
            else groups.Add([value]);
        if (groups.Count < 2) return null;
        var means = groups.Select(g => g.Average()).ToArray();
        var diffs = Enumerable.Range(1, means.Length - 1).Select(i => means[i] - means[i - 1])
            .Where(d => d >= 0.6 * size && d <= 1.6 * size).ToArray();
        if (diffs.Length == 0) return null;
        double pitch = diffs.OrderBy(v => v).First();
        int span = (int)Math.Round((means[^1] - means[0]) / pitch);
        if (span > 0) pitch = (means[^1] - means[0]) / span;
        var residuals = means.Select(v => v - Math.Round(v / pitch) * pitch).OrderBy(v => v).ToArray();
        return (residuals[residuals.Length / 2], pitch);
    }

    private (int Label, double Score) Classify(Mat bgr, PixelRect box, int icon)
    {
        int side = Math.Max(8, icon + 2 * Search);
        int baseX = (int)Math.Round(box.X + box.Width / 2d - side / 2d), baseY = (int)Math.Round(box.Y + box.Height / 2d - side / 2d);
        int canvas = TemplateSize + 2 * Search;

        List<(double Score, int Label)>? Scored(int dx, int dy)
        {
            int x1 = baseX + dx, y1 = baseY + dy;
            if (x1 < 0 || y1 < 0 || x1 + side > bgr.Width || y1 + side > bgr.Height) return null;
            using var iconMat = new Mat(bgr, new Rect(x1, y1, side, side));
            using var gray = new Mat(); Cv2.CvtColor(iconMat, gray, ColorConversionCodes.BGR2GRAY);
            using var resized = new Mat(); Cv2.Resize(gray, resized, new Size(canvas, canvas), 0, 0, InterpolationFlags.Area);
            using var detail = MinigameVision.Detail(resized, 2);
            var scores = new List<(double Score, int Label)>(_templates.Count);
            foreach (var (label, template) in _templates)
                scores.Add((MinigameVision.MatchMax(detail, template), label));
            return scores;
        }

        static (double Score, int Label) Top(List<(double Score, int Label)> scores)
        {
            double score = double.NegativeInfinity; int label = -1;
            foreach (var (s, l) in scores) if (s > score) { score = s; label = l; }
            return (score, label);
        }

        static double Other(List<(double Score, int Label)> scores, int label)
        {
            double other = -1;
            foreach (var (s, l) in scores) if (l != label) other = Math.Max(other, s);
            return other;
        }

        var center = Scored(0, 0);
        if (center == null) return (-1, 0);
        var (bestScore, bestLabel) = Top(center);
        double otherScore = Other(center, bestLabel);
        bool decided = bestScore >= Threshold + SweepTrigger && bestScore - otherScore >= Margin * 2;
        if (!decided && SweepRadius > 0 && _sweepLeft > 0)
        {
            _sweepLeft--;
            double floor = Threshold + SweepTrigger;
            for (int dy = -SweepRadius; dy <= SweepRadius; dy++)
            for (int dx = -SweepRadius; dx <= SweepRadius; dx++)
            {
                if (dx == 0 && dy == 0) continue;
                var got = Scored(dx, dy);
                if (got == null) continue;
                var (score, label) = Top(got);
                if (score <= bestScore + SweepGain || score < floor) continue;
                double other = Other(got, label);
                if (score - other < Margin) continue;
                bestScore = score; bestLabel = label; otherScore = other;
            }
        }
        if (bestScore < Threshold || bestScore - otherScore < Margin) return (-1, bestScore);
        return (bestLabel, bestScore);
    }

    public void Dispose()
    {
        foreach (var mat in _owned) mat.Dispose();
        _owned.Clear(); _templates.Clear(); _lastIcons.Clear();
    }
}
