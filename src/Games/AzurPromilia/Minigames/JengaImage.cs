using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Minigames;

/// <summary>祖赞卡之梯视觉：鸟连通域与未知雕塑轮廓（JengaDetector._find_birds / _unknown_piece 的逐函数移植）。</summary>
internal static class JengaImage
{
    // _find_birds：黄色连通域筛出鸟，再检查下方白色区域（颈/身）；按三种饱和度与最小面积/高度重试。
    internal static List<JengaPiece> FindBirds(Mat frame)
    {
        using var hsv = new Mat();
        using var top = new Mat(frame, new Rect(520, 0, 920, 450));
        Cv2.CvtColor(top, hsv, ColorConversionCodes.BGR2HSV);
        foreach (var (saturation, minimumArea, minimumHeight) in new[] { (80, 750, 35), (60, 750, 35), (60, 300, 20) })
        {
            using var yellow = new Mat();
            Cv2.InRange(hsv, new Scalar(15, saturation, 140), new Scalar(42, 255, 255), yellow);
            using var labels = new Mat();
            using var stats = new Mat();
            using var centroids = new Mat();
            int count = Cv2.ConnectedComponentsWithStats(yellow, labels, stats, centroids,
                PixelConnectivity.Connectivity8, MatType.CV_32S);
            var birds = new List<JengaPiece>();
            for (int i = 1; i < count; i++)
            {
                int x = stats.At<int>(i, 0), y = stats.At<int>(i, 1), w = stats.At<int>(i, 2);
                int h = stats.At<int>(i, 3), area = stats.At<int>(i, 4);
                if (!(minimumArea < area && area < 1600 && 27 <= w && w <= 45 &&
                      minimumHeight <= h && h <= 67 && y + h < 420)) continue;
                // 边缘碎片不能提供完整的鸟/身体 ROI。
                if (x < 8 || x + w + 8 > hsv.Cols) continue;
                using var roi = new Mat(hsv, new Rect(x - 8, y + h / 2, w + 16, h + 30 - h / 2));
                using var white = new Mat();
                Cv2.InRange(roi, new Scalar(0, 0, 155), new Scalar(179, 125, 255), white);
                if (Cv2.CountNonZero(white) > 250)
                    birds.Add(new JengaPiece(520 + x + w / 2.0, y, y + h + 12, w));
            }
            if (birds.Count > 0) return birds;
        }
        return [];
    }

    // _unknown_piece：景深让手中的雕塑相对模糊背景更清晰；两次 Canny 阈值重试并切掉横贯 ROI 的屋顶/栏杆行。
    internal static JengaPiece? UnknownPiece(Mat frame, JengaPiece bird)
    {
        int x1 = (int)(bird.X - 80), x2 = (int)(bird.X + 80);
        int y1 = (int)(bird.Bottom + 4), y2 = Math.Min(650, (int)(bird.Bottom + 245));
        if (x2 <= x1 || y2 <= y1) return null;
        using var gray = new Mat();
        using var region = new Mat(frame, new Rect(x1, y1, x2 - x1, y2 - y1));
        Cv2.CvtColor(region, gray, ColorConversionCodes.BGR2GRAY);
        JengaPiece? first = null;
        foreach (var (low, high) in new[] { (60.0, 140.0), (20.0, 60.0) })
        {
            using var edges = new Mat();
            Cv2.Canny(gray, edges, low, high);
            using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(11, 11));
            using var mask = new Mat();
            Cv2.MorphologyEx(edges, mask, MorphTypes.Close, kernel);
            Cv2.FindContours(mask, out Point[][] contours, out _, RetrievalModes.External,
                ContourApproximationModes.ApproxSimple);
            // 屋顶/栏杆可能碰到脚；只切掉横贯整个 ROI 的行，而不是接受背景宽度。
            using var filled = new Mat(mask.Size(), MatType.CV_8UC1, Scalar.All(0));
            Cv2.DrawContours(filled, contours, -1, Scalar.All(255), -1);
            int rowCount = filled.Rows;
            var rows = filled.AsRows<byte>();
            for (int row = 0; row < rowCount; row++)
            {
                var line = rows[row];
                int count = 0;
                foreach (byte value in line) if (value != 0) count++;
                if (count > 140) line.Clear();
            }
            Cv2.FindContours(filled, out contours, out _, RetrievalModes.External,
                ContourApproximationModes.ApproxSimple);
            var candidates = new List<JengaPiece>();
            foreach (Point[] contour in contours)
            {
                Rect rect = Cv2.BoundingRect(contour);
                if (45 <= rect.Width && rect.Width <= 140 && 95 <= rect.Height && rect.Height <= 230 &&
                    rect.Y < 90 && Math.Abs(rect.X + rect.Width / 2.0 - 80) < 20 && rect.X > 2 &&
                    rect.X + rect.Width < 158 && rect.Y + rect.Height < gray.Rows - 2)
                    candidates.Add(new JengaPiece(x1 + rect.X + rect.Width / 2.0, y1 + rect.Y,
                        y1 + rect.Y + rect.Height, rect.Width, 0.6));
            }
            if (candidates.Count > 0)
            {
                JengaPiece found = candidates[0];
                foreach (JengaPiece candidate in candidates)
                    if (candidate.Bottom - candidate.Top > found.Bottom - found.Top) found = candidate;
                if (first == null)
                {
                    first = found;
                    if (found.Bottom - found.Top >= 160) return found;
                }
                else if (Math.Abs(found.X - first.X) <= 18 && Math.Abs(found.Top - first.Top) <= 15 &&
                         found.Bottom >= first.Bottom + 12)
                {
                    // 逆光会把深色腿与清晰的脸/躯干分开。低对比轮廓确认同一完整雕塑时才缓存，避免缓存 100 像素残片。
                    return found;
                }
            }
        }
        return first;
    }
}
