using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Farm;

// Share the normalized 1080p image. A histogram avoids allocating and sorting
// thousands of red pixel positions on the combat thread.
internal sealed class RedRing
{
    private long _seen, _after;
    private double _peak, _previous;
    private int _shrinks;
    private bool _hasStar;

    public void Reset() => (_seen, _peak, _previous, _shrinks) = (0, 0, 0, 0);

    internal static unsafe double Radius(Mat image, Point? star)
    {
        if (image.Rows != 1080 || image.Cols != 1920 || image.Type() != MatType.CV_8UC3) return 0;
        static bool Red(byte* p) => p[2] >= 175 && p[2] - p[0] >= 65 && p[2] - p[1] >= 55;
        int n = 0, sx = 0, sy = 0;
        for (int y = 151; y < 907; y += 2)
        {
            byte* row = (byte*)image.Ptr(y);
            for (int x = 307; x < 1613; x += 2)
            {
                if (!Red(row + 3 * x)) continue;
                n++;
                sx += x;
                sy += y;
            }
        }
        if (n < 2000) return 0;
        double cx = star?.X ?? (double)sx / n, cy = star?.Y ?? (double)sy / n;
        Span<int> bins = stackalloc int[2204];
        bins.Clear();
        for (int y = 151; y < 907; y += 2)
        {
            byte* row = (byte*)image.Ptr(y);
            double dy = y - cy;
            for (int x = 307; x < 1613; x += 2)
            {
                if (!Red(row + 3 * x)) continue;
                double dx = x - cx;
                bins[(int)Math.Sqrt(dx * dx + dy * dy)]++;
            }
        }
        int rank = (n * 4 + 4) / 5;
        for (int r = 0; r < bins.Length; r++)
            if ((rank -= bins[r]) <= 0) return r / 1080d;
        return 0;
    }

    public bool Contracting(Mat image, Point? star, long now)
    {
        if (now < _after) return false;
        double radius = Radius(image, star);
        if (radius == 0)
        {
            if (now - _seen > 650) Reset();
            return false;
        }
        // Switching between a lock star and the red centroid changes the radius by itself.
        if (_seen == 0 || now - _seen > 1200 || _hasStar != star.HasValue)
        {
            _hasStar = star.HasValue;
            _peak = _previous = radius;
            _shrinks = 0;
        }
        _seen = now;
        _peak = Math.Max(_peak, radius);
        if (radius <= _previous - .008) _shrinks++;
        else if (radius > _previous + .015) _shrinks = 0;
        _previous = radius;
        double change = _peak - radius;
        if (!(_shrinks >= 2 && change >= .015 || change >= .035 && radius <= .16)) return false;
        _after = now + 2200;
        Reset();
        return true;
    }
}
