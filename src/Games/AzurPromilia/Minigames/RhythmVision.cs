using Apap.Core;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Minigames;

public sealed class RhythmVision
{
    public const double JudgeX = 587.0;
    private static readonly Dictionary<string, (Scalar Low, Scalar High)> Colors = new()
    {
        ["blue"] = (new Scalar(85, 45, 150), new Scalar(112, 220, 255)),
        ["red"] = (new Scalar(155, 45, 150), new Scalar(179, 220, 255)),
        ["purple"] = (new Scalar(113, 45, 150), new Scalar(145, 220, 255))
    };

    public (bool Active, List<RhythmNote> Notes) Read(Frame frame)
    {
        using var bgr = MinigameVision.Bgr(frame);
        using var normalized = MinigameVision.Normalize(bgr, 1920, 1080);
        return (LegendVisible(normalized), Detect(normalized));
    }

    private static bool LegendVisible(Mat bgr)
    {
        using var hsv = new Mat();
        Cv2.CvtColor(bgr, hsv, ColorConversionCodes.BGR2HSV);
        int[] ys = [678, 726, 774];
        int index = 0;
        foreach (var pair in Colors)
        {
            int cx = 1860, cy = ys[index++], radius = 14;
            if (radius > cx || cx + radius >= bgr.Width || radius > cy || cy + radius >= bgr.Height) return false;
            using var patch = new Mat(hsv, new Rect(cx - radius, cy - radius, radius * 2, radius * 2));
            using var small = new Mat(); Cv2.Resize(patch, small, new Size(28, 28));
            using var colored = new Mat(); Cv2.InRange(small, pair.Value.Low, pair.Value.High, colored);
            using var white = new Mat(); Cv2.InRange(small, new Scalar(0, 0, 225), new Scalar(179, 45, 255), white);
            if (Cv2.CountNonZero(colored) / 784d < 0.30 || Cv2.CountNonZero(white) / 784d < 0.025) return false;
        }
        return true;
    }

    private static List<RhythmNote> Detect(Mat bgr)
    {
        var roi = new Mat(bgr, new Rect(515, 475, 1385, 125));
        using var hsv = new Mat(); Cv2.CvtColor(roi, hsv, ColorConversionCodes.BGR2HSV);
        var notes = new List<RhythmNote>();
        foreach (var (color, bounds) in Colors)
        {
            using var mask = new Mat(); Cv2.InRange(hsv, bounds.Low, bounds.High, mask);
            using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(5, 5));
            Cv2.MorphologyEx(mask, mask, MorphTypes.Close, kernel);
            using var labels = new Mat(); using var stats = new Mat(); using var centres = new Mat();
            int count = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centres, PixelConnectivity.Connectivity8);
            using var bright = new Mat(); Cv2.InRange(hsv, new Scalar(bounds.Low.Val0, bounds.Low.Val1, 240), bounds.High, bright);
            Cv2.MorphologyEx(bright, bright, MorphTypes.Close, kernel);
            using var brightLabels = new Mat(); using var brightStats = new Mat(); using var brightCentres = new Mat();
            int brightCount = Cv2.ConnectedComponentsWithStats(bright, brightLabels, brightStats, brightCentres);
            var circles = new List<PixelRect>();
            for (int i = 1; i < brightCount; i++)
            {
                int x = brightStats.At<int>(i, 0), y = brightStats.At<int>(i, 1), w = brightStats.At<int>(i, 2), h = brightStats.At<int>(i, 3), area = brightStats.At<int>(i, 4);
                if (w is >= 50 and <= 80 && h is >= 45 and <= 85 && w / (double)h is >= 0.8 and <= 1.25 && area >= 1200)
                    circles.Add(new PixelRect(x, y, w, h));
            }
            for (int i = 1; i < count; i++)
            {
                int x = stats.At<int>(i, 0), y = stats.At<int>(i, 1), w = stats.At<int>(i, 2), h = stats.At<int>(i, 3), area = stats.At<int>(i, 4);
                bool isLong = w > 100;
                if (!(h >= 45 && h <= (isLong ? 105 : 85) && w >= 43 && area >= 1200) || y <= 0) continue;
                if (y + h >= roi.Height && (!isLong || y > 55 || area / (double)(w * h) < 0.50)) continue;
                if (y + h < roi.Height && area / (double)(w * h) < 0.38) continue;
                double radius = isLong ? 33.5 : w / 2d;
                double head = 515 + x + radius, tail = 515 + x + w - radius;
                if (head < JudgeX - 80) continue;
                // A circular head is emitted by the bright mask below; do not duplicate it here.
                if (!isLong && circles.Any(c => Math.Abs(c.X + c.Width / 2d - (x + w / 2d)) < 20)) continue;
                using var core = new Mat(hsv, new Rect(x, y, Math.Min(w, 67), h));
                using var white = new Mat(); Cv2.InRange(core, new Scalar(0, 0, 230), new Scalar(179, 45, 255), white);
                if (Cv2.CountNonZero(white) < 80) continue;
                notes.Add(new RhythmNote(color, head, tail, 475 + y + h / 2d, isLong));
            }
            foreach (var c in circles)
            {
                double head = 515 + c.X + c.Width / 2d;
                if (head < JudgeX - 80) continue;
                if (notes.Any(n => n.Color == color && Math.Abs(n.Head - head) < 25)) continue;
                using var patch = new Mat(hsv, new Rect(c.X, c.Y, c.Width, c.Height));
                using var white = new Mat(); Cv2.InRange(patch, new Scalar(0, 0, 230), new Scalar(179, 45, 255), white);
                if (Cv2.CountNonZero(white) >= 80)
                    notes.Add(new RhythmNote(color, head, head, 475 + c.Y + c.Height / 2d, false));
            }
        }
        return notes.OrderBy(n => n.Head).ToList();
    }
}
