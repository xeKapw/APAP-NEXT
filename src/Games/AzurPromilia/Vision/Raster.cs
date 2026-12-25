using Apap.Core;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Vision;

internal static class Raster
{
    public static Mat View(this Frame frame) =>
        Mat.FromPixelData(frame.Height, frame.Width, MatType.CV_8UC4, frame.Pixels, frame.Stride);

    public static Mat Crop(this Mat image, PixelRect r) => new(image, new Rect(r.X, r.Y, r.Width, r.Height));

    public static Mat Gray(this Mat source)
    {
        var result = new Mat();
        Cv2.CvtColor(source, result, source.Channels() == 4 ? ColorConversionCodes.BGRA2GRAY : ColorConversionCodes.BGR2GRAY);
        return result;
    }

    public static PixelRect? Template(Mat frame, PixelRect area, Mat pattern, Shape rule, double scale)
    {
        if (area.Width < 2 || area.Height < 2) return null;
        using var crop = frame.Crop(area);
        using var grayscale = crop.Gray();
        using var target = new Mat();
        Cv2.Resize(grayscale, target, default, 1 / scale, 1 / scale,
            scale > 1 ? InterpolationFlags.Area : InterpolationFlags.Linear);
        if (target.Width < pattern.Width || target.Height < pattern.Height) return null;
        // A white icon over a bright sky retains its outline in the highlights.
        if (rule.HighlightFloor > 0)
            Cv2.Subtract(target, Scalar.All(Math.Min(rule.HighlightFloor, 254)), target);
        using var scores = new Mat();
        Cv2.MatchTemplate(target, pattern, scores, TemplateMatchModes.CCoeffNormed);
        Cv2.MinMaxLoc(scores, out double low, out double high, out Point inverted, out Point best);
        if (rule.EitherPolarity && -low > high) (high, best) = (-low, inverted);
        if (high < rule.MinScore) return null;
        return new PixelRect(area.X + (int)Math.Round(best.X * scale), area.Y + (int)Math.Round(best.Y * scale),
            (int)Math.Round(pattern.Width * scale), (int)Math.Round(pattern.Height * scale));
    }

    public static double LightAt(Frame frame, double u, double v)
    {
        int x = Math.Clamp((int)u, 0, frame.Width - 2);
        int y = Math.Clamp((int)v, 0, frame.Height - 2);
        var p = frame.Pixels;
        int i = frame.Stride * y + 4 * x;
        double fx = u - x, fy = v - y;
        double top = Luma(p, i) * (1 - fx) + Luma(p, i + 4) * fx;
        i += frame.Stride;
        return top * (1 - fy) + (Luma(p, i) * (1 - fx) + Luma(p, i + 4) * fx) * fy;
    }

    private static double Luma(byte[] p, int i) => (29 * p[i] + 150 * p[i + 1] + 77 * p[i + 2]) * (1.0 / 256);
}
