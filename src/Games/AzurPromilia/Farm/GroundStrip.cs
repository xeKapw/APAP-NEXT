using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Farm;

// Scan a 600 x 450 crop around the projected feet. Each edge may have a
// different angle because the far end of the attack narrows in perspective.
internal sealed class GroundStrip : IDisposable
{
    private const int Width = 240, Center = 90 * Width + 120;
    private readonly Mat _green = new(), _small = new(), _red = new(), _blue = new(), _contrast = new();
    private long _last, _first, _after;
    private int _hits;
    private ulong _angles;
    internal bool Crossing { get; private set; }
    private bool _latched;
    internal static readonly Rect Region = new(660, 538, 600, 450);
    internal long First => _first;
    internal bool Pending => _hits > 0 && !_latched;

    public void Reset()
    {
        _last = _first = _after = 0;
        _hits = 0;
        _latched = false;
    }

    public bool Observe(Mat image, long now)
    {
        if (now - _last < 70 || now < _after) return false;
        if (now - _last > 220) _hits = 0;
        _last = now;
        using var crop = new Mat(image, Region);
        Cv2.Resize(crop, _small, new Size(Width, 180));
        Cv2.ExtractChannel(_small, _red, 2);
        Cv2.ExtractChannel(_small, _blue, 0);
        Cv2.ExtractChannel(_small, _green, 1);
        Cv2.Max(_blue, _green, _blue);
        Cv2.Subtract(_red, _blue, _contrast);
        Cv2.GaussianBlur(_contrast, _contrast, new Size(5, 5), 1);
        ulong angles = AcrossFeet();
        if (angles == 0)
        {
            _hits = 0;
            _latched = false;
            return false;
        }
        if ((Spread(_angles, 5) & angles) == 0) _hits = 0;
        _angles = angles;
        Crossing = (angles & ~Spread(angles & (~angles + 1), 10)) != 0;
        if (_hits++ == 0) _first = now;
        if (_latched || _hits < 2 || now - _first < 140) return false;
        _latched = true;
        _after = now + 650;
        return true;
    }

    // Directions wrap at 180 degrees. Retain all matches across consecutive samples.
    private static ulong Spread(ulong bits, int radius)
    {
        const ulong mask = (1UL << 60) - 1;
        for (int i = 0; i < radius; i++)
            bits = (bits | bits << 1 | bits >> 1 | bits >> 59 | bits << 59) & mask;
        return bits;
    }

    private unsafe ulong AcrossFeet()
    {
        byte* data = (byte*)_contrast.Data + Center;
        Span<int> sides = stackalloc int[120];
        sides.Clear();
        ulong strong = 0, partial = 0;
        for (int angle = 0; angle < 60; angle++)
        {
            var (sin, cos) = Math.SinCos(angle * Math.PI / 60);
            int Offset(int along, int across) => (int)Math.Round(along * cos - across * sin)
                + Width * (int)Math.Round(along * sin + across * cos);
            for (int sign = -1; sign <= 1; sign += 2)
            {
                int step = Offset(0, sign * 6);
                for (int d = 4; d <= 46; d += 2)
                {
                    int good = 0, positive = 0;
                    for (int k = 0; k < 20; k++)
                    {
                        // Alternate ends and reject weak lines early.
                        int along = (k % 2 == 0 ? 1 : -1) * (65 - k / 2 * 6);
                        int at = Offset(along, sign * d);
                        int inside = data[at - step];
                        if (inside >= 12 && inside - data[at + step] >= 7 &&
                            data[Offset(along, sign * (d / 2))] >= 7)
                        {
                            good++;
                            if (along > 0) positive++;
                        }
                        if (k - good >= 7) break;
                    }
                    if (good < 13 || positive < 5 || good - positive < 5) continue;
                    // Intersections hide some edge samples. A weaker pair needs another axis.
                    int side = sign > 0 ? 60 : 0;
                    sides[side + angle] = d + (good >= 16 ? 100 : 0);
                    if (good < 16) continue;
                    break;
                }
            }
        }
        // At the half-turn seam the normal reverses, swapping the two edge signs.
        for (int angle = 0; angle < 60; angle++)
        for (int side = 0; side <= 60; side += 60)
        {
            int edge = sides[side + angle];
            if (edge == 0) continue;
            for (int offset = 0; offset <= 7; offset++)
            {
                int j = angle - offset;
                int other = sides[j < 0 ? side + j + 60 : 60 - side + j];
                if (other == 0 || edge % 100 + other % 100 < 23) continue;
                if (other >= 100 && edge >= 100) strong |= 1UL << angle;
                else partial |= 1UL << angle;
            }
        }
        ulong all = partial | strong;
        return all != 0 && (all & ~Spread(all & (~all + 1), 10)) != 0 ? all : strong;
    }

    public void Dispose()
    {
        _green.Dispose();
        _small.Dispose();
        _red.Dispose();
        _blue.Dispose();
        _contrast.Dispose();
    }
}
