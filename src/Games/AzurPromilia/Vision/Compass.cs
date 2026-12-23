using Apap.Core;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Vision;

internal static class Compass
{
    // Pixel centres, relative to the integer centre of the 184 px reference crop.
    internal const double OffsetX = .47, OffsetY = -.41;
    internal const double HeadingThreshold = .56;
    private const int Radius = 11;
    private const int Side = 2 * Radius + 1;
    private static readonly float[][] Directions = Enumerable.Range(0, 120).Select(i => Weights(i * 3, true)).ToArray();
    private static readonly float[][] MapDirections = Enumerable.Range(0, 120).Select(i => Weights(i * 3, false)).ToArray();
    private static readonly (double X, double Y)[] Rays = Enumerable.Range(0, 360)
        .Select(i => (Math.Sin(i * Math.PI / 180), -Math.Cos(i * Math.PI / 180))).ToArray();

    // Pointed end, central cut-out and surrounding space distinguish the player from gold map icons.
    private static float[] Weights(int angle, bool mini)
    {
        double s = Math.Sin(angle * Math.PI / 180), c = Math.Cos(angle * Math.PI / 180);
        // The HUD tail notch is only a few pixels wide. Integrate its coverage once,
        // so a single pixel cannot switch the tip to a rear corner on rotation.
        int samples = mini ? 4 : 1;
        double cx = mini ? OffsetX : .35, cy = mini ? OffsetY : -.2;
        double taper = mini ? .44 : .375, width = mini ? 3.9 : 3.5;
        double edge = mini ? 4.5 : 4.3, tail = mini ? -5.8 : -5.4;
        int body = 0, notch = 0, space = 0;
        var weights = new float[Side * Side];
        var holes = new float[Side * Side];
        var outside = new float[Side * Side];
        for (int j = -Radius, n = 0; j <= Radius; j++)
        for (int i = -Radius; i <= Radius; i++, n++)
        for (int v = 0; v < samples; v++)
        for (int u = 0; u < samples; u++)
        {
            double x = i - cx + (u + .5) / samples - .5;
            double y = j - cy + (v + .5) / samples - .5;
            double along = x * s - y * c, across = Math.Abs(x * c + y * s);
            if (along is >= -4.7 and < -1.7 && across + Math.Abs(along + 4.7) * .55 < 2)
            {
                holes[n]++; notch++;
            }
            else if (along is >= -4.25 and <= 8 && across < width - along * taper)
            {
                weights[n]++; body++;
            }
            else if ((across > edge - along * taper || along < tail || along > 9) && x * x + y * y < 92)
            {
                outside[n]++; space++;
            }
        }
        for (int i = 0; i < weights.Length; i++)
            weights[i] = weights[i] / body - (mini ? .10f : .37f) * holes[i] / notch - .5f * outside[i] / space;
        return weights;
    }

    // As in Camera, map reference pixel centres to the scaled crop, including the half-pixel.
    // The reference offset is already in Directions, so do not add it a second time here.
    private static double Scaled(double pixel, double scale) => (pixel + .5) * scale - .5;

    private static float Gold(byte[] image, int k)
    {
        int b = image[k], g = image[k + 1], r = image[k + 2];
        return Math.Clamp((r - 212f) / 29, 0, 1) * Math.Clamp((g - 136f) / 35, 0, 1)
            * Math.Clamp((r - b - 22f) / 51, 0, 1);
    }

    public static (double Angle, double Score) Arrow(Frame frame, double x, double y, double scale) =>
        Match(frame, x, y, scale, Directions, scale != 1);

    public static double MapArrowScore(Frame frame, double x, double y, double scale) =>
        Match(frame, x, y, scale, MapDirections, false).Score;

    private static (double Angle, double Score) Match(Frame frame, double x, double y, double scale,
                                                      float[][] directions, bool interpolate)
    {
        Span<float> gold = stackalloc float[Side * Side];
        byte[] image = frame.Pixels;
        for (int j = -Radius, n = 0; j <= Radius; j++)
        for (int i = -Radius; i <= Radius; i++, n++)
        {
            if (!interpolate)
            {
                int u = Math.Clamp((int)Math.Round(x + i * scale), 0, frame.Width - 1);
                int v = Math.Clamp((int)Math.Round(y + j * scale), 0, frame.Height - 1);
                gold[n] = Gold(image, v * frame.Stride + 4 * u);
                continue;
            }
            double px = Math.Clamp(x + Scaled(i, scale), 0, frame.Width - 1);
            double py = Math.Clamp(y + Scaled(j, scale), 0, frame.Height - 1);
            int col = Math.Min((int)px, frame.Width - 2), row = Math.Min((int)py, frame.Height - 2);
            float fx = (float)(px - col), fy = (float)(py - row);
            int k = row * frame.Stride + 4 * col;
            float top = float.Lerp(Gold(image, k), Gold(image, k + 4), fx);
            k += frame.Stride;
            gold[n] = float.Lerp(top, float.Lerp(Gold(image, k), Gold(image, k + 4), fx), fy);
        }
        Span<float> scores = stackalloc float[120];
        float best = 0;
        int index = 0;
        for (int k = 0; k < directions.Length; k++)
        {
            var w = directions[k];
            float score = 0;
            for (int i = 0; i < w.Length; i++) score += w[i] * gold[i];
            scores[k] = score;
            if (score > best) (best, index) = (score, k);
        }
        if (best <= HeadingThreshold) return (index * 3, best);
        // A large gold icon can cover the notch and favour a rear corner. Only
        // suppress a competing direction when gold fills much more than the
        // arrow itself. A close runner-up alone is common on a scaled HUD.
        if (directions == Directions)
        {
            float coverage = 0;
            foreach (float pixel in gold) coverage += pixel;
            if (coverage > gold.Length * .375f)
                for (int j = 20; j <= scores.Length - 20; j++)
                    if (scores[(index + j) % scores.Length] >= best * .92f)
                        return (index * 3, HeadingThreshold); // retain rim evidence only
        }
        // Average the local lobe across north without letting an unrelated second peak pull it.
        double moment = 0, mass = 0;
        for (int j = -5; j <= 5; j++)
        {
            double weight = Math.Pow(Math.Max(0, scores[(index + j + scores.Length) % scores.Length]) / best, 12);
            moment += j * weight;
            mass += weight;
        }
        return ((360 + (index + moment / mass) * 3) % 360, best);
    }

    // The translucent camera cone adds two radial brightness edges. Neither edge is the character marker.
    public static double? Camera(Frame frame, PixelRect mini, HudProfile profile)
    {
        double scale = mini.Width / (2 * profile.Radius);
        double x = mini.Center.X + Scaled(OffsetX, scale);
        double y = mini.Center.Y + Scaled(OffsetY, scale);
        Span<double> edges = stackalloc double[360], scores = stackalloc double[360];
        for (int i = 0; i < 360; i++)
        {
            var u = Rays[(i + 4) % 360];
            var v = Rays[(i + 356) % 360];
            double sum = 0;
            for (double r = 12; r < 48; r += 1.5)
            {
                double a = Raster.LightAt(frame, x + u.X * r * scale, y + u.Y * r * scale);
                double b = Raster.LightAt(frame, x + v.X * r * scale, y + v.Y * r * scale);
                sum += Math.Clamp((a - b) / (66 - r), -1, 1);
            }
            edges[i] = sum / 24;
        }

        int half = Math.Clamp((int)Math.Round(profile.ArcDeg / 2), 10, 88);
        int best = 0;
        for (int i = 0; i < 360; i++)
        {
            scores[i] = 0;
            for (int j = half - 1; j <= half + 1; j++)
            {
                double a = edges[(i - j + 360) % 360], b = -edges[(i + j) % 360];
                scores[i] = Math.Max(scores[i], .56 * Math.Min(a, b) + .44 * Math.Max(a, b));
            }
            if (scores[i] > scores[best]) best = i;
        }
        double second = 0;
        for (int i = 14; i <= 346; i++) second = Math.Max(second, scores[(best + i) % 360]);
        return scores[best] > .36 && scores[best] - second > .055 ? best : null;
    }

    public static double Ring(Frame frame, int x, int y, double radius)
    {
        if (x - radius - 4 < 0 || y - radius - 4 < 0 || x + radius + 4 >= frame.Width ||
            y + radius + 4 >= frame.Height) return 0;
        double sum = 0;
        double delta = Math.Max(1.5, radius / 39);
        for (int i = 0; i < 360; i += 5)
        {
            var (u, v) = Rays[i];
            double center = Raster.LightAt(frame, x + radius * u, y + radius * v);
            double inner = Raster.LightAt(frame, x + (radius - delta) * u, y + (radius - delta) * v);
            double outer = Raster.LightAt(frame, x + (radius + delta) * u, y + (radius + delta) * v);
            sum += Math.Clamp(center - .5 * (inner + outer), -16, 16);
        }
        return sum / 72;
    }

    // For displaced HUDs and the movable marker on a full map, search connected gold components.
    public static Rect[] Candidates(Mat image, PixelRect region, double scale)
    {
        if (region.Width <= 0 || region.Height <= 0) return [];
        using var crop = image.Crop(region);
        using var binary = new Mat();
        Cv2.InRange(crop, new Scalar(5, 137, 211, 0), new Scalar(209, 250, 255, 255), binary);
        Cv2.FindContours(binary, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        return contours.Select(Cv2.BoundingRect)
            .Where(r => r.Width > 6 * scale && r.Height > 6 * scale && r.Width < 45 * scale &&
                        r.Height < 45 * scale && Math.Min(r.Width, r.Height) >= .55 * Math.Max(r.Width, r.Height))
            .Select(r => new Rect(region.X + r.X, region.Y + r.Y, r.Width, r.Height)).ToArray();
    }
}
