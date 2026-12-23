namespace Apap.Games.AzurPromilia.Vision;

/// <summary>Atlas visibility and current cone evidence are separate from measured camera rotation.</summary>
public readonly record struct CameraBearing(double Angle, double Prior, double Live)
{
    private const int Bins = 180; // two degrees per bin
    private readonly record struct Sample(int X, int Y, int Bin);
    private static readonly Sample[] Ring = BuildRing();

    private static Sample[] BuildRing()
    {
        var samples = new List<Sample>();
        for (int y = -47; y <= 47; y += 2)
        for (int x = -47; x <= 47; x += 2)
        {
            if (x * x + y * y is <= 169 or >= 2304) continue;
            int bin = (int)Math.Round(Math.Atan2(x, -y) * 90 / Math.PI);
            samples.Add(new(x, y, (bin + Bins) % Bins));
        }
        return samples.ToArray();
    }

    public bool Reliable => Prior >= .45 && Live >= .65;

    // Evaluate the uniform-mask experiment at the registered pixels, not on a separately installed map.
    internal static int Visibility(int low, int high, out int threshold)
    {
        threshold = high + Math.Max(4, (255 - high + 24) / 25);
        if (threshold >= 255) return 0;
        int need = 100 * (threshold - low + 1), headroom = 255 - low;
        if (need <= 8 * headroom) return 3;
        if (need <= 17 * headroom) return 2;
        return need <= 24 * headroom ? 1 : 0;
    }

    // Both images are 5x5 smoothed at minimap scale. The arrow and outer HUD rim never vote.
    public static CameraBearing? Read(byte[] map, int width, int center, byte[] hud, double registration) =>
        ReadWindow(map, width, center, hud, registration, 25);

    internal static CameraBearing? ReadWindow(byte[] map, int width, int center, byte[] hud, double registration,
        int half)
    {
        Span<int> histogram = stackalloc int[129];
        histogram.Clear();
        foreach (var s in Ring)
        {
            int diff = hud[(92 + s.Y) * 184 + 92 + s.X] - map[center + s.Y * width + s.X];
            histogram[Math.Clamp(diff, -64, 64) + 64]++;
        }
        // Background median after allowing about one quarter of the ring for the brighter cone.
        int bias = -64, remaining = Ring.Length * 3 / 8;
        while ((remaining -= histogram[bias + 64]) > 0) bias++;
        if (Math.Abs(bias) > 16) return null;

        Span<int> hits = stackalloc int[Bins];
        hits.Clear();
        int visible = 0, total = 0;
        foreach (var s in Ring)
        {
            int i = center + s.Y * width + s.X;
            int low = 255, high = 0;
            for (int row = i - width; row <= i + width; row += width)
            for (int j = row - 1; j <= row + 1; j++)
            {
                low = Math.Min(low, map[j]);
                high = Math.Max(high, map[j]);
            }
            int weight = Visibility(low, high, out int threshold);
            visible += weight;
            int light = hud[(92 + s.Y) * 184 + 92 + s.X] - bias;
            // A badge much brighter than even the inner cone is not a camera observation.
            if (light < threshold || light > high + (255 - high) * .32 + 4) continue;
            hits[s.Bin] += weight;
            total += weight;
        }
        if (total < visible * .08 || total > visible * .42 || total == 0) return null;
        Span<int> windows = stackalloc int[Bins];
        int sum = 0, peak = 0;
        for (int i = -half; i <= half; i++) sum += hits[(i + Bins) % Bins];
        for (int i = 0; i < Bins; i++)
        {
            windows[i] = sum;
            if (sum > windows[peak]) peak = i;
            sum += hits[(i + half + 1) % Bins] - hits[(i + Bins - half) % Bins];
        }
        int runner = 0;
        for (int i = 14; i <= Bins - 14; i++) runner = Math.Max(runner, windows[(peak + i) % Bins]);
        double purity = (double)windows[peak] / total;
        double margin = (double)(windows[peak] - runner) / total;
        double live = Math.Clamp((purity - .55) / .35, 0, 1) * Math.Clamp(margin / .22, 0, 1)
            * Math.Clamp((registration - .40) / .20, 0, 1);
        return new(peak * 2, visible / (3d * Ring.Length), live);
    }
}
