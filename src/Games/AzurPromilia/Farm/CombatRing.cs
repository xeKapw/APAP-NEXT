using System.Numerics;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Farm;

internal enum RingColor { None, Red, Gold, Strip }

// The broken inner ring barely moves. Track two distinct radii per colour so a
// brighter inner arc doesn't hide the shrinking outer one. Coordinates are 480x270.
internal sealed class CombatRing : IDisposable
{
    private const int Rays = 64, Range = 236, Pad = Range + 50, Stride = 480 + 2 * Pad;
    private static readonly int[] Offsets = BuildOffsets();
    private readonly Mat _small = new();
    // Dark padding keeps off-screen arcs from wrapping onto another row.
    private readonly byte[] _colors = new byte[Stride * (270 + 2 * Pad)];
    private readonly Arc[] _previous = new Arc[4];
    private long _last = -1, _after;
    internal Rect Hit { get; private set; }

    private readonly record struct Arc(int X, int Y, int Radius, int Score)
    {
        public bool ShrinksTo(Arc next, int drift) =>
            Radius >= 58 && next.Radius >= 36 && next.Radius * 100 <= Radius * 88 &&
            next.Radius * 100 >= Radius * 36 && Score >= 15 && next.Score >= 15 && Score + next.Score >= 42 &&
            (X - next.X) * (X - next.X) + (Y - next.Y) * (Y - next.Y) <= drift * drift;
    }

    private static int[] BuildOffsets()
    {
        var offsets = new int[Rays * Range];
        for (int a = 0; a < Rays; a++)
        {
            var (sin, cos) = Math.SinCos(a * Math.Tau / Rays);
            for (int r = 0; r < Range; r++)
                offsets[r * Rays + a] = (int)Math.Round(r * cos) + (int)Math.Round(r * sin) * Stride;
        }
        return offsets;
    }

    public void Dispose() => _small.Dispose();

    public void Reset()
    {
        _last = -1;
        _after = 0;
        Array.Clear(_previous);
    }

    public RingColor Observe(Mat image, Point? star, long captured, RingAction enabled)
    {
        if (captured <= _last || captured < _after) return RingColor.None;
        if (captured - _last > 210) Array.Clear(_previous);
        _last = captured;
        if (star is not { } marker)
        {
            Array.Clear(_previous);
            return RingColor.None;
        }
        // Area averaging washes out the narrow outer rim when the target is far away.
        Cv2.Resize(image, _small, new Size(480, 270), 0, 0, InterpolationFlags.Linear);
        int mask = Colors() & (int)enabled;
        Span<Arc> current = stackalloc Arc[4];
        current.Clear();
        if (mask != 0) FindArcs(marker, mask, current);
        // A red silhouette may fit a second, weaker arc inside the golden counter cue.
        for (int index = 0; index < current.Length; index++)
        {
            int i = index ^ 2;
            int first = i & ~1;
            // Red wing outlines jump with the lock marker. Allow more motion for aerial counters.
            int drift = first == 0 ? 24 : 36;
            if (!_previous[first].ShrinksTo(current[i], drift) && !_previous[first + 1].ShrinksTo(current[i], drift)) continue;
            // Ignore the rest of this flash, but allow another attack in a short chain.
            var hit = current[i];
            Hit = new((hit.X - hit.Radius) * 4, (hit.Y - hit.Radius) * 4, hit.Radius * 8, hit.Radius * 8);
            _after = captured + 350;
            Array.Clear(_previous);
            return first == 0 ? RingColor.Red : RingColor.Gold;
        }
        current.CopyTo(_previous);
        return RingColor.None;
    }

    private unsafe int Colors()
    {
        int red = 0, gold = 0;
        for (int y = 11; y < 242; y++)
        {
            byte* row = (byte*)_small.Ptr(y);
            for (int x = 35; x < 431; x++)
            {
                byte* p = row + x * 3;
                int b = p[0], g = p[1], r = p[2];
                byte color = 0;
                if (r > 185 && r - g > 61 && r - b > 22 && b - g < 88) { color = 1; red++; }
                if (r >= 216 && g >= 151 && r - b >= 18 && b - g < 11 && r - g is > -7 and < 91)
                { color |= 2; gold++; }
                _colors[(y + Pad) * Stride + x + Pad] = color;
            }
        }
        return (red >= 60 ? 1 : 0) | (gold >= 60 ? 2 : 0);
    }

    private void FindArcs(Point marker, int mask, Span<Arc> current)
    {
        Span<ulong> red = stackalloc ulong[Range], gold = stackalloc ulong[Range];
        // The lock star follows the target, but is often below the centre of the flash.
        int cx = (int)Math.Round(marker.X / 4d), cy = (int)Math.Round(marker.Y / 4d);
        ReadOnlySpan<(int X, int Y)> centres = [
            (-10,-23), (-10,-12), (-10,-3), (-10,8), (0,-23), (0,-12), (0,-3), (0,8),
            (10,-23), (10,-12), (10,-3), (10,8), (-45,0), (45,0), (0,-45), (0,45)];
        foreach (var (dx, dy) in centres)
        {
            int x = cx + dx, y = cy + dy;
            int center = (y + Pad) * Stride + x + Pad;
            for (int r = 0; r < Range; r++)
            {
                ulong a = 0, b = 0;
                for (int i = 0; i < Rays; i++)
                {
                    ulong color = _colors[center + Offsets[r * Rays + i]];
                    a |= (color & 1) << i;
                    b |= (color >> 1) << i;
                }
                red[r] = a;
                gold[r] = b;
            }
            if ((mask & 1) != 0) Peaks(red, x, y, current[..2]);
            if ((mask & 2) != 0) Peaks(gold, x, y, current[2..]);
        }
    }

    private static void Peaks(ReadOnlySpan<ulong> rays, int x, int y, Span<Arc> best)
    {
        // Each bit votes once per angle. Downweight solid fills (numbers, beams
        // and explosions) that are also lit on either side of the candidate arc.
        static ulong Band(ReadOnlySpan<ulong> m, int r) => m[r - 2] | m[r - 1] | m[r] | m[r + 1] | m[r + 2];
        for (int r = 26; r < Range - 14; r++)
        {
            ulong near = Band(rays, r) | rays[r - 3] | rays[r + 3];
            ulong sides = Band(rays, r - 10) | Band(rays, r + 10);
            int score = (BitOperations.PopCount(near) + 2 * BitOperations.PopCount(near & ~sides) + 1) / 3;
            if (score < 15 || score <= best[1].Score) continue;
            // Wings and bright weapon trails often cover just one side of a circle.
            int sectors = 0;
            for (ulong votes = near & ~sides; votes != 0; votes >>= 8)
                if ((votes & 255) != 0) sectors++;
            if (sectors < 4) continue;
            var arc = new Arc(x, y, r, score);
            bool distinct = Math.Abs(r - best[0].Radius) > 15;
            if (score > best[0].Score)
            {
                if (distinct) best[1] = best[0];
                else if (Math.Abs(r - best[1].Radius) <= 15) best[1] = default;
                best[0] = arc;
            }
            else if (distinct) best[1] = arc;
        }
    }
}
