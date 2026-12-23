using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Farm;

// The marker moves with the enemy. Work on the same normalized BGR view as FarmVision.
public static class LockStar
{
    public static unsafe Point? Find(Mat frame)
    {
        // The live view is 1080p. A diagnostic crop keeps the original pixel scale.
        int width = frame.Cols, height = frame.Rows;
        if (width <= 18 || height <= 18 || frame.Type() != MatType.CV_8UC3) return null;
        long stride = frame.Step();
        byte* start = (byte*)frame.Ptr(0);
        int best = 0;
        Point? result = null;
        // The white core is wider than the sampling grid. Refine candidates at pixel resolution.
        for (int y = 9; y < height - 9; y += 3)
        {
            byte* row = start + y * stride;
            for (int x = 9; x < width - 9; x += 3)
            {
                byte* p = row + x * 3;
                if (!White(p) || !White(p - 3) || !White(p + 3)) continue;
                if (!Red(p + stride * 6 + 9) && !Red(p - stride * 6 - 9) &&
                    !Red(p + stride * 6 - 9) && !Red(p - stride * 6 + 9)) continue;
                for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    byte* c = p + dy * stride + dx * 3;
                    if (!Bright(c) || !Bright(c - 3) || !Bright(c + 3) ||
                        !Bright(c - stride) || !Bright(c + stride)) continue;
                    int halo = 0, gaps = 0, axes = 0, diagonals = 0;
                    for (int sign = -1; sign <= 1; sign += 2)
                    {
                        long v = stride * sign;
                        int h = 3 * sign;
                        if (White(c + 6 * v) && White(c + 5 * v)) axes++;
                        if (White(c + 6 * h) && White(c + 5 * h)) axes++;
                        for (int side = -1; side <= 1; side += 2)
                        {
                            if (White(c + 4 * v + side * 12) && White(c + 3 * v + side * 9)) diagonals++;
                            byte* a = c + 6 * v + side * 9;
                            byte* b = c + 3 * v + side * 18;
                            if (Red(a)) halo++;
                            if (Red(b)) halo++;
                            if (a[1] < 180) gaps++;
                            if (b[1] < 180) gaps++;
                        }
                    }
                    int score = axes + diagonals + halo;
                    // A solid bright icon lacks the dark gaps separating the eight rays.
                    if (axes < 3 || diagonals < 3 || gaps < 7 || halo < 5 || score < 13 || score <= best) continue;
                    best = score;
                    result = new Point(x + dx, y + dy);
                }
            }
        }
        GC.KeepAlive(frame);
        return result;
    }

    private static unsafe bool White(byte* p) => p[1] >= 195 && p[0] >= 180 && p[2] >= 210;
    private static unsafe bool Bright(byte* p) => p[1] >= 225 && p[0] >= 215 && p[2] >= 230;
    private static unsafe bool Red(byte* p) => Vision.CombatMarks.HaloPixel(p[0], p[1], p[2]);
}
