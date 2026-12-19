using Apap.Games.AzurPromilia;
using OpenCvSharp;

namespace Apap.Desktop;

internal sealed class AtlasTiles : IDisposable
{
    public const int CssTileSize = 256;
    public const int TilePixels = 512;
    // One source pixel of real adjacent imagery on each edge, displayed at half a CSS pixel.
    private const int Bleed = 1;
    private const int OutputPixels = TilePixels + 2 * Bleed;
    public const int MinZoom = -8;
    public const int MaxZoom = 6;
    private const int OverviewMaxEdge = 2048;
    private const long IdleEvictMs = 30_000;

    private static readonly ImageEncodingParam[] TileJpegParams = [new(ImwriteFlags.JpegQuality, 92)];
    private static readonly ImageEncodingParam[] OverviewJpegParams = [new(ImwriteFlags.JpegQuality, 88)];
    private static readonly ImageEncodingParam[] TilePngParams = [new(ImwriteFlags.PngCompression, 1)];
    private static readonly byte[] BlankPng = BuildBlankPng();

    private readonly Lock _gate = new();
    private readonly Lock _loadGate = new();
    private Pyramid? _current;
    private long _lastAccessMs;
    private bool _disposed;

    public (byte[] Bytes, string ContentType)? RenderTile(string path, AtlasInfo atlas, int z, int x, int y)
    {
        if (z is < MinZoom or > MaxZoom || atlas.MetersPerPixel <= 0 || atlas.Width <= 0 || atlas.Height <= 0)
            return null;

        double span = CssTileSize / (atlas.MetersPerPixel * Math.Pow(2.0, z));
        if (!double.IsFinite(span) || span <= 0) return null;

        double sx0 = x * span, sy0 = y * span;
        double sx1 = sx0 + span, sy1 = sy0 + span;
        if (sx1 <= 0 || sy1 <= 0 || sx0 >= atlas.Width || sy0 >= atlas.Height)
            return (BlankPng, "image/png");

        var pyramid = Acquire(path, atlas.Revision);
        if (pyramid == null) return null;
        try
        {
            if (sx1 <= 0 || sy1 <= 0 || sx0 >= pyramid.Width || sy0 >= pyramid.Height)
                return (BlankPng, "image/png");

            double step = span / TilePixels;
            int level = Math.Clamp((int)Math.Floor(Math.Log2(Math.Max(1.0, step))), 0, pyramid.Levels.Length - 1);
            var src = pyramid.Levels[level];
            double kx = src.Width / (double)pyramid.Width;
            double ky = src.Height / (double)pyramid.Height;
            double ax = step * kx;
            double ay = step * ky;
            double bx = (sx0 + (0.5 - Bleed) * step) * kx - 0.5;
            double by = (sy0 + (0.5 - Bleed) * step) * ky - 0.5;

            using var transform = new Mat(2, 3, MatType.CV_64FC1);
            transform.Set(0, 0, ax);
            transform.Set(0, 1, 0.0);
            transform.Set(0, 2, bx);
            transform.Set(1, 0, 0.0);
            transform.Set(1, 1, ay);
            transform.Set(1, 2, by);

            var interp = ax < 0.999 || ay < 0.999 ? InterpolationFlags.Cubic : InterpolationFlags.Linear;
            using var tile = new Mat();
            Cv2.WarpAffine(src, tile, transform, new Size(OutputPixels, OutputPixels),
                interp | InterpolationFlags.WarpInverseMap, BorderTypes.Replicate);

            bool partial = sx0 < 0 || sy0 < 0 || sx1 > pyramid.Width || sy1 > pyramid.Height;
            if (!partial && !pyramid.HasAlpha)
                return (tile.ToBytes(".jpg", TileJpegParams), "image/jpeg");

            using var bgra = pyramid.HasAlpha ? null : new Mat();
            var output = tile;
            if (bgra != null)
            {
                Cv2.CvtColor(tile, bgra, ColorConversionCodes.BGR2BGRA);
                output = bgra;
            }
            if (partial)
            {
                int u0 = Math.Clamp((int)Math.Ceiling(-sx0 / step - 0.5) + Bleed, 0, OutputPixels);
                int u1 = Math.Clamp((int)Math.Floor((pyramid.Width - sx0) / step - 0.5) + 1 + Bleed, 0, OutputPixels);
                int v0 = Math.Clamp((int)Math.Ceiling(-sy0 / step - 0.5) + Bleed, 0, OutputPixels);
                int v1 = Math.Clamp((int)Math.Floor((pyramid.Height - sy0) / step - 0.5) + 1 + Bleed, 0, OutputPixels);
                if (u0 >= u1 || v0 >= v1) return (BlankPng, "image/png");
                if (v0 > 0) output[new Rect(0, 0, OutputPixels, v0)].SetTo(Scalar.All(0));
                if (v1 < OutputPixels) output[new Rect(0, v1, OutputPixels, OutputPixels - v1)].SetTo(Scalar.All(0));
                if (u0 > 0) output[new Rect(0, v0, u0, v1 - v0)].SetTo(Scalar.All(0));
                if (u1 < OutputPixels) output[new Rect(u1, v0, OutputPixels - u1, v1 - v0)].SetTo(Scalar.All(0));
            }
            return (output.ToBytes(".png", TilePngParams), "image/png");
        }
        finally
        {
            pyramid.Release();
        }
    }

    public void TouchMiniMap(GameAssets assets)
    {
        lock (_gate)
            if (_current?.Matches(assets.MapPath!, assets.Atlas.Revision) == true) _lastAccessMs = Environment.TickCount64;
    }

    public System.Windows.Media.Imaging.BitmapSource? MiniMap(GameAssets assets, WorldPoint center, double meters, int size)
    {
        var atlas = assets.Atlas;
        var pyramid = Acquire(assets.MapPath!, atlas.Revision);
        if (pyramid == null) return null;
        try
        {
            double step = meters / (size * atlas.MetersPerPixel);
            int level = Math.Clamp((int)Math.Floor(Math.Log2(step)), 0, pyramid.Levels.Length - 1);
            var src = pyramid.Levels[level];
            using var transform = new Mat(2, 3, MatType.CV_64FC1, Scalar.All(0));
            double sx = src.Width / (double)pyramid.Width, sy = src.Height / (double)pyramid.Height;
            transform.Set(0, 0, step * sx);
            transform.Set(1, 1, step * sy);
            transform.Set(0, 2, (center.X - meters / 2.0) / atlas.MetersPerPixel * sx);
            transform.Set(1, 2, (center.Y - meters / 2.0) / atlas.MetersPerPixel * sy);
            using var image = new Mat();
            Cv2.WarpAffine(src, image, transform, new Size(size, size), InterpolationFlags.Linear | InterpolationFlags.WarpInverseMap);
            var format = pyramid.HasAlpha ? System.Windows.Media.PixelFormats.Bgra32 : System.Windows.Media.PixelFormats.Bgr24;
            int stride = (int)image.Step();
            var result = System.Windows.Media.Imaging.BitmapSource.Create(size, size, 96, 96, format, null, image.Data, stride * size, stride);
            result.Freeze();
            return result;
        }
        finally { pyramid.Release(); }
    }

    public (byte[] Bytes, string ContentType)? RenderOverview(string path, AtlasInfo atlas)
    {
        var pyramid = Acquire(path, atlas.Revision);
        if (pyramid == null) return null;
        try
        {
            return (pyramid.GetOverview(), "image/jpeg");
        }
        finally
        {
            pyramid.Release();
        }
    }

    public void TrimIdle()
    {
        Pyramid? stale = null;
        lock (_gate)
        {
            if (_current != null && Environment.TickCount64 - _lastAccessMs >= IdleEvictMs)
            {
                stale = _current;
                _current = null;
            }
        }
        stale?.Retire();
    }

    public void Dispose()
    {
        Pyramid? active;
        lock (_gate)
        {
            _disposed = true;
            active = _current;
            _current = null;
        }
        active?.Retire();
    }

    private Pyramid? Acquire(string path, string revision)
    {
        lock (_gate)
        {
            if (_disposed) return null;
            if (_current != null && _current.Matches(path, revision))
            {
                _lastAccessMs = Environment.TickCount64;
                _current.AddRef();
                return _current;
            }
        }

        lock (_loadGate)
        {
            lock (_gate)
            {
                if (_disposed) return null;
                if (_current != null && _current.Matches(path, revision))
                {
                    _lastAccessMs = Environment.TickCount64;
                    _current.AddRef();
                    return _current;
                }
            }

            Pyramid? built;
            try { built = BuildPyramid(path, revision); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or OpenCVException)
            {
                return null;
            }
            if (built == null) return null;

            Pyramid? previous = null;
            lock (_gate)
            {
                if (_disposed)
                {
                    built.Retire();
                    return null;
                }
                previous = _current;
                _current = built;
                _lastAccessMs = Environment.TickCount64;
                built.AddRef();
            }
            previous?.Retire();
            return built;
        }
    }

    private static Pyramid? BuildPyramid(string path, string revision)
    {
        if (!File.Exists(path)) return null;
        var bytes = File.ReadAllBytes(path);
        using var decoded = Cv2.ImDecode(bytes, ImreadModes.Unchanged);
        if (decoded.Empty() || decoded.Width <= 0 || decoded.Height <= 0) return null;

        Mat baseLevel;
        bool hasAlpha = false;
        if (decoded.Channels() == 4)
        {
            using var alpha = decoded.ExtractChannel(3);
            Cv2.MinMaxLoc(alpha, out double minAlpha, out _);
            if (minAlpha < 255.0)
            {
                // Retain the native buffer instead of copying the entire 8192px atlas.
                baseLevel = new Mat(decoded, new Rect(0, 0, decoded.Width, decoded.Height));
                hasAlpha = true;
            }
            else
            {
                baseLevel = new Mat();
                Cv2.CvtColor(decoded, baseLevel, ColorConversionCodes.BGRA2BGR);
            }
        }
        else if (decoded.Channels() == 1)
        {
            baseLevel = new Mat();
            Cv2.CvtColor(decoded, baseLevel, ColorConversionCodes.GRAY2BGR);
        }
        else if (decoded.Channels() == 3)
        {
            baseLevel = new Mat(decoded, new Rect(0, 0, decoded.Width, decoded.Height));
        }
        else
        {
            return null;
        }

        var levels = new List<Mat> { baseLevel };
        try
        {
            var prev = baseLevel;
            int pw = prev.Width, ph = prev.Height;
            while (Math.Max(pw, ph) > TilePixels)
            {
                pw = Math.Max(1, (pw + 1) / 2);
                ph = Math.Max(1, (ph + 1) / 2);
                var next = new Mat();
                Cv2.Resize(prev, next, new Size(pw, ph), 0, 0, InterpolationFlags.Area);
                levels.Add(next);
                prev = next;
            }
            return new Pyramid(path, revision, baseLevel.Width, baseLevel.Height, hasAlpha, levels.ToArray());
        }
        catch
        {
            foreach (var mat in levels) mat.Dispose();
            throw;
        }
    }

    private static byte[] BuildBlankPng()
    {
        using var empty = new Mat(1, 1, MatType.CV_8UC4, Scalar.All(0));
        return empty.ToBytes(".png", TilePngParams);
    }

    private sealed class Pyramid(string path, string revision, int width, int height, bool hasAlpha, Mat[] levels)
    {
        private readonly Lock _state = new();
        private int _refs;
        private bool _retired;
        private byte[]? _overview;

        public int Width => width;
        public int Height => height;
        public bool HasAlpha => hasAlpha;
        public Mat[] Levels => levels;

        public bool Matches(string candidatePath, string candidateRevision) =>
            string.Equals(path, candidatePath, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(revision, candidateRevision, StringComparison.Ordinal);

        public void AddRef()
        {
            lock (_state) _refs++;
        }

        public void Release()
        {
            bool dispose;
            lock (_state)
            {
                _refs--;
                dispose = _retired && _refs == 0;
            }
            if (dispose) DisposeMats();
        }

        public void Retire()
        {
            bool dispose;
            lock (_state)
            {
                _retired = true;
                dispose = _refs == 0;
            }
            if (dispose) DisposeMats();
        }

        public byte[] GetOverview()
        {
            var cached = Volatile.Read(ref _overview);
            if (cached != null) return cached;
            var source = levels.FirstOrDefault(m => Math.Max(m.Width, m.Height) <= OverviewMaxEdge) ?? levels[^1];
            byte[] encoded;
            if (source.Channels() == 4)
            {
                using var bgr = new Mat();
                Cv2.CvtColor(source, bgr, ColorConversionCodes.BGRA2BGR);
                encoded = bgr.ToBytes(".jpg", OverviewJpegParams);
            }
            else
            {
                encoded = source.ToBytes(".jpg", OverviewJpegParams);
            }
            Volatile.Write(ref _overview, encoded);
            return encoded;
        }

        private void DisposeMats()
        {
            foreach (var mat in levels) mat.Dispose();
        }
    }
}
