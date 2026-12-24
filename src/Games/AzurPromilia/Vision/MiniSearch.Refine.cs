using Apap.Core;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Vision;

internal sealed partial class MiniSearch
{
    // The ordinary matcher has already rejected competing peaks. Only fit a translation in
    // a small neighbourhood of that peak, with the same HUD exclusions as the initial fix.
    public WorldPoint Refine(Frame frame, PixelRect region, WorldPoint seed, CancellationToken token)
    {
        using var patch = TerrainPatch(frame, region, ignore, true, out _);
        if (patch == null) return seed;
        const int margin = 8;
        double sx = seed.X / metersX - Half, sy = seed.Y / metersY - Half;
        int x = (int)Math.Round(sx) - margin, y = (int)Math.Round(sy) - margin;
        int size = Tile + 2 * margin;
        if (x < 0 || y < 0 || x + size > terrain.Width || y + size > terrain.Height) return seed;
        using var field = new Mat(terrain, new Rect(x, y, size, size));
        using var valid = new Mat();
        Cv2.InRange(patch, new Scalar(128), new Scalar(128), valid);
        double dx = sx - x, dy = sy - y;
        for (int scale = 4; scale >= 1; scale /= 2)
        {
            token.ThrowIfCancellationRequested();
            int n = Tile / scale, w = size / scale;
            using var a = ReduceTo(field, w);
            using var b = ReduceTo(patch, n);
            using var m = ReduceTo(valid, n);
            a.GetArray(out byte[] reference);
            b.GetArray(out byte[] observed);
            m.GetArray(out byte[] masked);
            var fit = Fit(reference, w, observed, masked, n, dx / scale, dy / scale);
            if (fit == null) continue;
            double nx = fit.Value.X * scale, ny = fit.Value.Y * scale;
            if (double.Hypot(nx + x - sx, ny + y - sy) > 1.1) continue;
            if (scale == 1)
            {
                // Require improvement over the original subpixel peak at full resolution.
                var before = Residual(reference, w, observed, masked, n, sx - x, sy - y);
                var after = Residual(reference, w, observed, masked, n, nx, ny);
                if (after >= before) return seed;
                return Position(new(x + nx, y + ny));
            }
            dx = nx;
            dy = ny;
        }
        return seed;
    }

    private static Mat ReduceTo(Mat source, int size)
    {
        var level = new Mat();
        Cv2.Resize(source, level, new Size(size, size), interpolation: InterpolationFlags.Area);
        return level;
    }

    private static double Sample(byte[] a, int w, double x, double y)
    {
        int i = (int)x, j = (int)y, k = j * w + i;
        double u = x - i, v = y - j;
        return (a[k] * (1 - u) + a[k + 1] * u) * (1 - v) +
            (a[k + w] * (1 - u) + a[k + w + 1] * u) * v;
    }

    private static double Residual(byte[] a, int w, byte[] b, byte[] mask, int n, double dx, double dy)
    {
        double cost = 0;
        for (int j = 2; j < n - 2; j += 2)
        for (int i = 2; i < n - 2; i += 2)
            if (mask[j * n + i] == 0)
                cost += Math.Min(24, Math.Abs(Sample(a, w, i + dx, j + dy) - b[j * n + i]));
        return cost;
    }

    // Two-parameter Gauss-Newton. Robust loss suppresses residual icons, foliage and the camera cone.
    private static Point2d? Fit(byte[] a, int w, byte[] b, byte[] mask, int n, double dx, double dy)
    {
        for (int step = 0; step < 5; step++)
        {
            if (dx < 0 || dy < 0 || dx > w - n || dy > w - n) return null;
            double xx = 0, yy = 0, xy = 0, ex = 0, ey = 0;
            int count = 0;
            for (int j = 2; j < n - 2; j++)
            for (int i = 2; i < n - 2; i++)
            {
                int k = j * n + i;
                if (mask[k] != 0) continue;
                double x = i + dx, y = j + dy;
                double gx = (Sample(a, w, x + 1, y) - Sample(a, w, x - 1, y)) * .5;
                double gy = (Sample(a, w, x, y + 1) - Sample(a, w, x, y - 1)) * .5;
                if (gx * gx + gy * gy < 9) continue;
                double error = b[k] - Sample(a, w, x, y);
                double weight = 12 / Math.Max(12, Math.Abs(error));
                xx += weight * gx * gx;
                xy += weight * gx * gy;
                yy += weight * gy * gy;
                ex += weight * gx * error;
                ey += weight * gy * error;
                count++;
            }
            double det = xx * yy - xy * xy;
            if (count < n * n / 24 || det <= .02 * (xx + yy) * (xx + yy)) return null;
            double u = (yy * ex - xy * ey) / det, v = (xx * ey - xy * ex) / det;
            dx += Math.Clamp(u, -.45, .45);
            dy += Math.Clamp(v, -.45, .45);
            if (u * u + v * v < .0001) break;
        }
        return new(dx, dy);
    }
}
