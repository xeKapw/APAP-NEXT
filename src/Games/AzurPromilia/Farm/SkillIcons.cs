using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Farm;

/// <summary>Whether Q, E and R can be cast. Null means the icon could not be judged.</summary>
internal readonly record struct SkillReadiness(bool? Q, bool? E, bool? R, bool HudVisible, double? Brightness = null);

/// <summary>The three skill buttons at the bottom right of a 1920 x 1080 frame.</summary>
internal static unsafe class SkillIcons
{
    // Button centre and radius as fractions of the frame: Q, E, R from left to right.
    private static readonly (double X, double Y, double Radius)[] Buttons =
        [(0.8564, 0.9134, 0.0356), (0.9070, 0.9134, 0.0356), (0.9580, 0.9134, 0.0356)];
    private const double DarkestUsable = 120, LeastContrast = 22;
    internal static ReadOnlySpan<(double X, double Y, double Radius)> Regions => Buttons;

    /// <summary>A padded square around one button. The centre is relative to Left and Top.</summary>
    private readonly record struct Window(int Left, int Top, int Width, int Height, int CentreX, int CentreY, int Radius);

    public static SkillReadiness Read(Mat frame, bool readCooldowns = true)
    {
        int width = frame.Cols, height = frame.Rows;
        if (width < 640 || height < 360) return default;
        int originX = (int)(width * 0.80), originY = (int)(height * 0.83);
        using var corner = frame.SubMat(originY, height, originX, width);
        using var hsv = new Mat();
        Cv2.CvtColor(corner, hsv, ColorConversionCodes.BGR2HSV);
        // An ultimate hides every icon, so the key letters under the buttons are checked first.
        if (!LettersVisible(hsv, width, height, originX, originY)) return default;
        if (!readCooldowns) return new(null, null, null, true);
        return new(Ring(hsv, Buttons[0], width, height, originX, originY),
            Charge(hsv, Buttons[1], width, height, originX, originY, out var brightness),
            Ring(hsv, Buttons[2], width, height, originX, originY), true, brightness);
    }

    private static bool LettersVisible(Mat hsv, int width, int height, int originX, int originY)
    {
        int top = (int)(height * 0.945) - originY, bottom = (int)(height * 0.985) - originY;
        int left = (int)(width * 0.84) - originX, right = (int)(width * 0.97) - originX;
        if (top < 0 || left < 0 || bottom > hsv.Rows || right > hsv.Cols) return false;
        int white = 0;
        for (int y = top; y < bottom; y++)
        {
            var row = (Vec3b*)hsv.Ptr(y);
            for (int x = left; x < right; x++)
                if (row[x].Item2 >= 200 && row[x].Item1 <= 55) white++;
        }
        return white >= Math.Max(18, (int)(28 * Math.Pow(height / 1080.0, 2)));
    }

    private static Window? Around((double X, double Y, double Radius) button, Mat corner, int width, int height,
        int originX, int originY)
    {
        int centreX = (int)Math.Round(width * button.X) - originX, centreY = (int)Math.Round(height * button.Y) - originY;
        int radius = Math.Max(12, (int)Math.Round(height * button.Radius));
        int pad = (int)Math.Round(radius * 1.18) + 2;
        int left = Math.Max(0, centreX - pad), top = Math.Max(0, centreY - pad);
        int right = Math.Min(corner.Cols, centreX + pad + 1), bottom = Math.Min(corner.Rows, centreY + pad + 1);
        return right - left < radius || bottom - top < radius
            ? null : new(left, top, right - left, bottom - top, centreX - left, centreY - top, radius);
    }

    /// <summary>Q and R: a charging skill shows a blue progress arc, a full one a closed white ring.</summary>
    private static bool? Ring(Mat hsv, (double X, double Y, double Radius) button, int width, int height, int originX, int originY)
    {
        if (Around(button, hsv, width, height, originX, originY) is not { } window) return null;
        int inner = 0, ring = 0, white = 0, brightest = 0;
        double sum = 0, square = 0;
        Span<int> quadrant = stackalloc int[4], lit = stackalloc int[4];
        quadrant.Clear();
        lit.Clear();
        double innerEdge = Math.Pow(window.Radius * 0.65, 2), ringInner = Math.Pow(window.Radius * 0.84, 2);
        double ringOuter = Math.Pow(window.Radius * 1.08, 2);
        for (int y = window.Top; y < window.Top + window.Height; y++)
        {
            var row = (Vec3b*)hsv.Ptr(y);
            for (int x = window.Left; x < window.Left + window.Width; x++)
            {
                Vec3b pixel = row[x];
                int dx = x - window.Left - window.CentreX, dy = y - window.Top - window.CentreY;
                int distance = dx * dx + dy * dy;
                if (pixel.Item2 > brightest) brightest = pixel.Item2;
                if (distance <= innerEdge)
                {
                    inner++;
                    sum += pixel.Item2;
                    square += (double)pixel.Item2 * pixel.Item2;
                }
                if (distance < ringInner || distance > ringOuter) continue;
                int part = (dx >= 0 ? 1 : 0) + (dy >= 0 ? 2 : 0);
                ring++;
                quadrant[part]++;
                // A full ring is pure white. All four quadrants need a share, so one highlight is not enough.
                if (pixel.Item2 < 218 || pixel.Item1 > 48) continue;
                white++;
                lit[part]++;
            }
        }
        if (inner == 0) return null;
        double mean = sum / inner;
        // A dark or flat icon is not a skill button: leave it unjudged.
        if (brightest < DarkestUsable || Math.Sqrt(Math.Max(0, square / inner - mean * mean)) < LeastContrast || ring < 20)
            return null;
        double ratio = white / (double)ring;
        int balanced = 0;
        for (int part = 0; part < 4; part++)
            if (quadrant[part] >= 4 && lit[part] / (double)quadrant[part] >= 0.20) balanced++;
        if (ratio >= 0.28 && balanced == 4) return true;
        return ratio <= 0.08 ? false : null;
    }

    /// <summary>E: on cooldown a white digit sits in the middle of a darkened icon. Otherwise it is ready.</summary>
    private static bool? Charge(Mat hsv, (double X, double Y, double Radius) button, int width, int height, int originX, int originY, out double? brightness)
    {
        brightness = null;
        if (Around(button, hsv, width, height, originX, originY) is not { } window) return null;
        int inner = 0, brightest = 0;
        double sum = 0, square = 0;
        Span<int> histogram = stackalloc int[256];
        histogram.Clear();
        int pixels = 0, total = 0;
        double innerEdge = Math.Pow(window.Radius * 0.65, 2), buttonEdge = Math.Pow(window.Radius * 0.92, 2);
        for (int y = window.Top; y < window.Top + window.Height; y++)
        {
            var row = (Vec3b*)hsv.Ptr(y);
            for (int x = window.Left; x < window.Left + window.Width; x++)
            {
                Vec3b pixel = row[x];
                int dx = x - window.Left - window.CentreX, dy = y - window.Top - window.CentreY;
                int distance = dx * dx + dy * dy;
                if (pixel.Item2 > brightest) brightest = pixel.Item2;
                if (distance <= innerEdge)
                {
                    inner++;
                    sum += pixel.Item2;
                    square += (double)pixel.Item2 * pixel.Item2;
                }
                if (distance <= buttonEdge)
                {
                    pixels++;
                    total += pixel.Item2;
                    histogram[pixel.Item2]++;
                }
            }
        }
        if (inner == 0) return null;
        double mean = sum / inner;
        if (brightest < DarkestUsable || Math.Sqrt(Math.Max(0, square / inner - mean * mean)) < LeastContrast) return null;
        brightness = (double)total / pixels;

        // The cooldown shade darkens the lower quarter of the button; the digit is the white stroke in its centre.
        int digitRadius = Math.Max(8, (int)Math.Round(window.Radius * 0.58));
        int left = Math.Max(0, window.CentreX - digitRadius), top = Math.Max(0, window.CentreY - digitRadius);
        int right = Math.Min(window.Width, window.CentreX + digitRadius + 1), bottom = Math.Min(window.Height, window.CentreY + digitRadius + 1);
        using var strokes = new Mat(bottom - top, right - left, MatType.CV_8UC1, Scalar.All(0));
        for (int y = top; y < bottom; y++)
        {
            var row = (Vec3b*)hsv.Ptr(window.Top + y);
            var target = (byte*)strokes.Ptr(y - top);
            for (int x = left; x < right; x++)
                if (row[window.Left + x].Item2 >= 235 && row[window.Left + x].Item1 <= 35) target[x - left] = 255;
        }
        int minHeight = Math.Max(8, (int)Math.Round(window.Radius * 0.30)), maxHeight = Math.Max(12, (int)Math.Round(window.Radius * 0.55));
        int maxWidth = Math.Max(6, (int)Math.Round(window.Radius * 0.42));
        double centreX = window.CentreX - left, centreY = window.CentreY - top, reach = window.Radius * 0.22;
        using var labels = new Mat();
        using var stats = new Mat();
        using var centres = new Mat();
        Cv2.ConnectedComponentsWithStats(strokes, labels, stats, centres, PixelConnectivity.Connectivity8);
        bool digit = false;
        int count = stats.Rows;
        for (int i = 1; i < count && !digit; i++)
        {
            int w = stats.Get<int>(i, 2), h = stats.Get<int>(i, 3), area = stats.Get<int>(i, 4);
            double x = Coordinate(centres, i, 0), y = Coordinate(centres, i, 1);
            digit = minHeight <= h && h <= maxHeight && w >= 2 && w <= maxWidth && area >= 20 &&
                area / (double)(w * h) >= 0.28 && Math.Abs(x - centreX) <= reach && Math.Abs(y - centreY) <= reach;
        }
        return digit && Quarter(histogram, pixels) <= 135 ? false : true;
    }

    // The centroid depth differs between OpenCV builds.
    private static double Coordinate(Mat centres, int row, int column) =>
        centres.Depth() == MatType.CV_32F ? centres.Get<float>(row, column) : centres.Get<double>(row, column);

    /// <summary>Lower quartile with linear interpolation, as numpy computes it.</summary>
    private static double Quarter(ReadOnlySpan<int> histogram, int pixels)
    {
        double position = .25 * (pixels - 1);
        int low = (int)position, count = 0, lower = 0;
        for (int i = 0; i < histogram.Length; i++)
        {
            int end = count + histogram[i];
            if (count <= low && low < end) lower = i;
            if (end > low + 1) return lower + (position - low) * (i - lower);
            count = end;
        }
        return lower;
    }
}
