using Apap.Core;
using OpenCvSharp;
using OpenCvSharp.Features2D;

namespace Apap.Games.AzurPromilia.Vision;

/// <summary>One atlas per selected map. Use from the decision loop, never from the capture thread.</summary>
public sealed class MapLocator : IDisposable
{
    private readonly MiniSearch mini;
    private readonly Mat reference = new(), descriptors = new();
    private readonly SIFT sift = SIFT.Create(16000, contrastThreshold: .025);
    private readonly FlannBasedMatcher index = new();
    private readonly double referenceMeters;
    private KeyPoint[]? features;

    public MapLocator(string mapPath, double metersPerPixel, double? miniMetersPerPixel1080 = null,
        string? cacheDirectory = null)
        : this(mapPath, metersPerPixel, miniMetersPerPixel1080, cacheDirectory, null) { }

    internal MapLocator(string mapPath, double metersPerPixel, double? miniMetersPerPixel1080,
        string? cacheDirectory, string? bundledDirectory)
    {
        var bytes = File.ReadAllBytes(mapPath);
        using var original = Cv2.ImDecode(bytes, ImreadModes.Grayscale);
        if (original.Empty()) throw new InvalidDataException("vision.mapImage");
        double ratio = Math.Min(1, 2560.0 / Math.Max(original.Width, original.Height));
        Cv2.Resize(original, reference, default, ratio, ratio, InterpolationFlags.Area);
        referenceMeters = metersPerPixel / ratio;
        mini = new MiniSearch(original, metersPerPixel,
            miniMetersPerPixel1080 is > 0 ? miniMetersPerPixel1080.Value : MiniSearch.DefaultScale,
            cacheDirectory, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)), bundledDirectory);
    }

    public byte TerrainScore(WorldPoint point) => mini.TerrainScore(point);
    internal int? CameraScore(WorldPoint point) => mini.CameraScore(point);

    internal CameraBearing? Camera(Frame frame, Scene scene, WorldPoint point, double score) =>
        scene.FrameId == frame.Sequence && scene.Page == "ap.world" && scene.Overlay == null &&
        scene.MiniMap is { Width: > 0, Height: > 0 } area && area.Intersect(frame.Content) == area && score >= .46
            ? mini.Camera(frame, area, point, score) : null;

    public CameraBearing? ReadCamera(Frame frame, Scene scene, WorldPoint point, double score) =>
        CameraQuality.Allows(CameraScore(point)) ? Camera(frame, scene, point, score) : null;

    public MiniFix? LocatePrecise(Frame frame, Scene scene, WorldPoint nearby, CancellationToken token)
    {
        if (scene.Page != "ap.world" || scene.Overlay != null || scene.MiniMap is not { } region ||
            LocateMini(frame, scene, nearby, false, token) is not { Position: { } seed } fix) return null;
        return fix with { Position = mini.Refine(frame, region, seed, token) };
    }

    public MiniFix? LocateMini(Frame frame, Scene scene, WorldPoint? nearby,
        bool wide = false, CancellationToken token = default)
    {
        if (scene.FrameId != frame.Sequence || scene.MiniMap is not { } region) return null;
        return LocateMini(frame, region, nearby, wide, token);
    }

    public MiniFix? LocateMini(Frame frame, PixelRect region, WorldPoint? nearby,
        bool wide = false, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (region.Intersect(frame.Content) != region) return null;
        return mini.Match(frame, region, nearby, wide, token);
    }

    public MapFix? LocateMap(Frame frame, Scene scene, CancellationToken token = default)
    {
        // The tracked marker's panel stays open while the original click is re-registered.
        bool tracked = scene.Overlay == "ap.marker" && scene.Hits.ContainsKey("pinTracked") &&
            scene.Hits.ContainsKey("pinDelete") && !scene.Hits.ContainsKey("pinCreate");
        if (scene.FrameId != frame.Sequence || scene.Page is not ("ap.map" or "ap.region" or "ap.unknown") ||
            scene.Overlay is not (null or "ap.teleport") && !tracked) return null;
        token.ThrowIfCancellationRequested();

        // Only the reference index is persistent. Every pan, zoom or map re-open gets a new transform.
        if (features is null)
        {
            sift.DetectAndCompute(reference, null, out features, descriptors);
            if (features.Length >= 2)
            {
                index.Add([descriptors]);
                index.Train();
            }
        }
        if (features.Length < 2) return null;
        PixelRect viewport = scene.Hits.GetValueOrDefault("mapView", frame.Content).Intersect(frame.Content);
        if (viewport.Width < 2 || viewport.Height < 2) return null;
        token.ThrowIfCancellationRequested();
        using var image = frame.View();
        using var crop = image.Crop(viewport);
        using var gray = crop.Gray();
        using var probe = new Mat();
        double shrink = Math.Min(1, 1344.0 / Math.Max(gray.Width, gray.Height));
        Cv2.Resize(gray, probe, default, shrink, shrink, InterpolationFlags.Area);
        using var detail = new Mat();
        sift.DetectAndCompute(probe, null, out var visible, detail);
        if (visible.Length < 6) return null;
        token.ThrowIfCancellationRequested();

        // A repeated texture may send many features to one atlas point. Retain each point only once.
        var pairs = index.KnnMatch(detail, 2)
            .Where(p => p.Length == 2 && p[0].Distance < .75 * p[1].Distance)
            .Select(p => p[0]).OrderBy(m => m.Distance).DistinctBy(m => m.TrainIdx).ToArray();
        if (pairs.Length < 6) return null;
        var source = pairs.Select(p => visible[p.QueryIdx].Pt).ToArray();
        var target = pairs.Select(p => features[p.TrainIdx].Pt).ToArray();
        using var sourceMat = Mat.FromArray(source);
        using var targetMat = Mat.FromArray(target);
        using var mask = new Mat();
        using var transform = Cv2.EstimateAffinePartial2D(sourceMat, targetMat, mask,
            ransacReprojThreshold: 3, maxIters: 3000);
        if (transform is null || transform.Empty()) return null;
        int inliers = Cv2.CountNonZero(mask);
        if (inliers < 6 || inliers * 5 < pairs.Length) return null;
        var region = Cv2.BoundingRect(source.Where((_, i) => mask.At<byte>(i) != 0).ToArray());
        if (region.Width < probe.Width * .08 || region.Height < probe.Height * .08) return null;

        double a = transform.At<double>(0, 0) * referenceMeters * shrink;
        double b = transform.At<double>(1, 0) * referenceMeters * shrink;
        if (!(a * a + b * b > 0)) return null;
        double tx = transform.At<double>(0, 2) * referenceMeters - a * viewport.X + b * viewport.Y;
        double ty = transform.At<double>(1, 2) * referenceMeters - b * viewport.X - a * viewport.Y;
        token.ThrowIfCancellationRequested();

        var marker = FindPlayer(frame, image, viewport);
        return new MapFix(a, b, tx, ty, viewport, marker, inliers / (double)pairs.Length, inliers);
    }

    // Marker detection does not assume the camera centres on the player, or that a waypoint is a player.
    private static Pixel? FindPlayer(Frame frame, Mat image, PixelRect viewport)
    {
        double scale = frame.Content.Height / 1080.0;
        double best = 0, second = 0;
        Pixel? marker = null;
        foreach (var box in Compass.Candidates(image, viewport, scale))
        {
            double size = Math.Max(box.Width, box.Height) / 14.0;
            int cx = box.X + box.Width / 2, cy = box.Y + box.Height / 2;
            double highest = 0;
            Pixel center = default;
            for (int x = -2; x <= 2; x++)
            for (int y = -2; y <= 2; y++)
            {
                int u = cx + (int)Math.Round(x * size), v = cy + (int)Math.Round(y * size);
                double score = Compass.MapArrowScore(frame, u, v, size);
                if (score <= highest) continue;
                highest = score;
                center = new(u, v);
            }
            if (highest > best)
            {
                second = best;
                best = highest;
                marker = center;
            }
            else second = Math.Max(second, highest);
        }
        return best > .6 && best - second > .09 ? marker : null;
    }

    public void Dispose()
    {
        index.Dispose();
        descriptors.Dispose();
        sift.Dispose();
        reference.Dispose();
        mini.Dispose();
    }
}
