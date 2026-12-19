using Apap.Core;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Vision;

public sealed record OverlayView(MapFix? Map, WorldPoint? Player, double? Heading, bool Detail = false,
    double Zoom = 1, double X = 0, double Y = 0, bool SettingsOnly = false)
{
    public bool Large => Map != null || SettingsOnly;
}

// Read-only consumer of retained capture frames. Never share mutable matcher state with a job.
public sealed class OverlayReader(GameAssets assets, Settings settings, ReadText text, GameAssets? alternate = null) : IDisposable
{
    private GameAssets? _display;
    public GameAssets DisplayAssets { get => _display ?? assets; private set => _display = value; }
    public event Action? RegionChanging;
    private MapLocator? _alternateLocator;
    private readonly GameVision _vision = new(assets.VisualRoot, settings.GameLocale, text,
        assets.ModelRoot, assets.Pages, settings.OcrEngine);
    private PositionContinuity _position = new(), _probe = new();
    private GameAssets? _world;
    private long _probeAt;
    private bool _confirming;
    private readonly Mat _key = new();
    private readonly Mat _gray = new(), _small = new(), _scores = new();
    private Frame? _reference;
    private MapLocator? _locator;
    private MapLocator LocatorFor(GameAssets source) => source == assets
        ? _locator ??= new(source.MapPath!, source.Atlas.MetersPerPixel, 1 / settings.MiniPixelsPerMeter)
        : _alternateLocator ??= new(source.MapPath!, source.Atlas.MetersPerPixel, 1 / settings.MiniPixelsPerMeter);
    private string? _previous;
    private OverlayView? _anchor;
    private OverlayView? _prediction;
    private long _at;

    public async ValueTask<OverlayView?> Read(Frame frame, ProgressView? live, bool mini, bool large, CancellationToken token,
        bool patrol = false)
    {
        // Patrol has already identified the HUD and validated the pose. Never start a competing mini search.
        if (patrol)
        {
            DisplayAssets = assets;
            _world = assets;
            _confirming = false;
            _probeAt = 0;
            ClearAnchor();
            _previous = live?.Page;
            _position.Reset();
            if (!mini || live is not { Page: "ap.world", Overlay: "" }) return null;
            return new(null, frame.CapturedMs - live.PoseMs is >= 0 and < 200 ? live.Pose : null, live.HeadingDeg);
        }
        if (large && _anchor != null && frame.CapturedMs >= _at &&
            Track(frame, _anchor) is { } tracked) return tracked;
        ClearAnchor();
        var scene = await _vision.ObserveAsync(frame, _previous, null, token).ConfigureAwait(false);
        _previous = scene.Page;
        var region = scene.Page is "ap.map" or "ap.region" ? OverlayRegion.Read(scene.Hits.Keys, scene.Overlay == "ap.teleport") : null;
        var previous = DisplayAssets;
        // Browsing a different region does not imply the player has travelled there.
        DisplayAssets = _world ?? (assets.MapPath == null && alternate?.MapPath != null ? alternate : assets);
        if (region == null && previous != DisplayAssets) RegionChanging?.Invoke();
        if (mini && scene is { Page: "ap.world", Overlay: null, MiniMap: not null })
        {
            if (live?.Pose is { } measured && live.Page == scene.Page && frame.CapturedMs - live.PoseMs is >= 0 and < 200)
            {
                _position.Reset();
                _confirming = false;
                _world = DisplayAssets = assets;
                return new(null, measured, scene.HeadingDeg);
            }
            var fix = DisplayAssets.MapPath == null ? null : LocatorFor(DisplayAssets).LocateMini(frame, scene, _position.Position, _position.Wide || _position.Position == null, token);
            var check = _position.Check(scene, frame.CapturedMs, frame.CaptureId, 0, fix, settings.MoveMetersPerSecond, false);
            bool probe = _position.Wide || DisplayAssets.MapPath == null;
            if (check == PositionCheck.Relocate) _position.RecheckAfterMap();
            if (check == PositionCheck.Accept)
            {
                _world = DisplayAssets;
                _confirming = false;
                _probeAt = 0;
                return new(null, _position.Position, scene.HeadingDeg);
            }
            var other = DisplayAssets == assets ? alternate : assets;
            if (!scene.InCombat && other?.MapPath != null && (_confirming || probe && frame.CapturedMs >= _probeAt))
            {
                // Require two consistent measurements on the other atlas. A failed global search backs off.
                if (!_confirming) _probe.RecheckAfterMap();
                var candidate = LocatorFor(other).LocateMini(frame, scene, null, true, token);
                var result = _probe.Check(scene, frame.CapturedMs, frame.CaptureId, 0, candidate, settings.MoveMetersPerSecond, false);
                _confirming = result == PositionCheck.Wait;
                _probeAt = frame.CapturedMs + 1000;
                if (result == PositionCheck.Accept)
                {
                    (_position, _probe) = (_probe, _position);
                    RegionChanging?.Invoke();
                    _world = DisplayAssets = other;
                    _probeAt = 0;
                    return new(null, _position.Position, scene.HeadingDeg);
                }
            }
            return new(null, null, scene.HeadingDeg);
        }
        _position.Reset();
        _confirming = false;
        _probeAt = 0;
        if (region == null) return null;
        var button = new OverlayView(null, null, null, SettingsOnly: true);
        if (!large) return button;
        if (region == "") DisplayAssets = previous;
        else if (region == alternate?.Atlas.Id) DisplayAssets = alternate;
        else if (region == assets.Atlas.Id) DisplayAssets = assets;
        else return button;
        if (DisplayAssets != previous) RegionChanging?.Invoke();
        var map = Locate();
        if (map == null && region == "" && alternate != null && scene.Hits.ContainsKey("mapSwitch"))
        {
            var first = DisplayAssets;
            DisplayAssets = first == assets ? alternate : assets;
            RegionChanging?.Invoke();
            map = Locate();
            if (map == null) DisplayAssets = first;
        }
        if (map == null) return button;
        Gray(frame, _key);
        _reference = frame.Retain();
        _at = frame.CapturedMs;
        return _anchor = new(map, null, null, scene.Overlay == "ap.teleport");

        MapFix? Locate()
        {
            if (DisplayAssets.MapPath == null) return null;
            return LocatorFor(DisplayAssets).LocateMap(frame, scene, token);
        }
    }

    private void ClearAnchor()
    {
        _reference?.Dispose();
        _reference = null;
        _anchor = null;
        _prediction = null;
    }

    private void Gray(Frame frame, Mat output)
    {
        using var source = frame.View();
        Cv2.Resize(source, _small, new Size(frame.Width / 3, frame.Height / 3), 0, 0, InterpolationFlags.Area);
        Cv2.CvtColor(_small, output, ColorConversionCodes.BGRA2GRAY);
    }

    // Match separated patches against the last registered frame, never integrate successive deltas.
    private OverlayView? Track(Frame frame, OverlayView anchor)
    {
        if (_reference is not { } key || frame.Width != key.Width || frame.Height != key.Height ||
            frame.Content != key.Content || frame.Stride != key.Stride || frame.CaptureId != key.CaptureId) return null;
        int length = frame.Stride * frame.Height;
        if (frame.Pixels.AsSpan(0, length).SequenceEqual(key.Pixels.AsSpan(0, length))) return _prediction = anchor;
        // A 3:1 crop is pixel-aligned with the key only at divisible resolutions.
        // The previous transform narrows the search, never supplies a measurement.
        if (frame.CapturedMs - _at < 600 && frame.Width % 3 == 0 && frame.Height % 3 == 0)
        {
            using var source = frame.View();
            if (Match(anchor, source) is { } fast) return _prediction = fast;
        }
        var gray = _gray;
        Gray(frame, gray);
        if (gray.Size() != _key.Size()) return null;
        if (Cv2.Norm(gray, _key, NormTypes.L1) == 0) return _prediction = anchor;
        // Only reuse unchanged pixels indefinitely. Re-register moving views periodically.
        if (frame.CapturedMs - _at >= 600) return null;
        return _prediction = Match(anchor, null);
    }

    private OverlayView? Match(OverlayView anchor, Mat? source)
    {
        var prediction = source == null ? anchor : _prediction ?? anchor;
        int radius = source == null ? 100 : 34;
        var v = anchor.Map!.Viewport;
        var pairs = new List<(double X, double Y, double U, double V)>(4);
        for (int i = 1; i <= 3; i += 2)
        for (int j = 1; j <= 3; j += 2)
        {
            int x = (v.X + v.Width * i / 4) / 3, y = (v.Y + v.Height * j / 4) / 3;
            const int r = 18;
            if (x < r || y < r || x + r >= _key.Width || y + r >= _key.Height) return null;
            int u = (int)Math.Round(x * prediction.Zoom + prediction.X / 3);
            int v0 = (int)Math.Round(y * prediction.Zoom + prediction.Y / 3);
            int l = Math.Max(0, u - radius), t = Math.Max(0, v0 - radius);
            int w = Math.Min(_key.Width, u + radius) - l, h = Math.Min(_key.Height, v0 + radius) - t;
            if (w < r * 2 || h < r * 2) return null;
            using var patch = new Mat(_key, new Rect(x - r, y - r, r * 2, r * 2));
            using var search = source == null ? new Mat(_gray, new Rect(l, t, w, h)) : null;
            if (source != null)
            {
                using var crop = new Mat(source, new Rect(l * 3, t * 3, w * 3, h * 3));
                Cv2.Resize(crop, _small, new Size(w, h), 0, 0, InterpolationFlags.Area);
                Cv2.CvtColor(_small, _gray, ColorConversionCodes.BGRA2GRAY);
            }
            Cv2.MatchTemplate(search ?? _gray, patch, _scores, TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(_scores, out _, out double score, out _, out Point peak);
            if (source != null && score < .96) return null;
            if (score >= .89) pairs.Add((x * 3, y * 3, (l + peak.X + r) * 3, (t + peak.Y + r) * 3));
        }
        if (pairs.Count < (source == null ? 3 : 4)) return null;
        double a = pairs.Average(p => p.X), b = pairs.Average(p => p.Y);
        double zoom = pairs.Sum(p => (p.X - a) * p.U + (p.Y - b) * p.V) /
            pairs.Sum(p => (p.X - a) * (p.X - a) + (p.Y - b) * (p.Y - b));
        double dx = pairs.Average(p => p.U) - a * zoom, dy = pairs.Average(p => p.V) - b * zoom;
        if (zoom is < .8 or > 1.2 || pairs.Any(p => Math.Abs(p.X * zoom + dx - p.U) > 4 ||
            Math.Abs(p.Y * zoom + dy - p.V) > 4)) return null;
        return anchor with { Zoom = zoom, X = dx, Y = dy };
    }

    public void Dispose()
    {
        ClearAnchor();
        _vision.Dispose(); _locator?.Dispose(); _alternateLocator?.Dispose(); _key.Dispose();
        _small.Dispose(); _gray.Dispose(); _scores.Dispose();
    }
}
