using Apap.Core;

namespace Apap.Games.AzurPromilia.Vision;

public sealed record OverlayView(MapFix? Map, WorldPoint? Player, double? Heading, bool Detail = false,
    bool SettingsOnly = false, bool Dim = false, bool Located = true)
{
    public bool Large => Map != null || SettingsOnly;
}

// Read-only consumer of retained capture frames. Never share mutable matcher state with a job.
public sealed class OverlayReader(GameAssets assets, Settings settings, ReadText text, GameAssets? alternate = null) : IDisposable
{
    private GameAssets? _display;
    private readonly OverlayPose _pose = new();
    public void ResetPose() { _pose.Reset(); ClearAnchor(); }
    public GameAssets DisplayAssets { get => _display ?? assets; private set => _display = value; }
    public event Action? RegionChanging;
    private MapLocator? _alternateLocator;
    private readonly GameVision _vision = new(assets.VisualRoot, settings.GameLocale, text,
        assets.ModelRoot, assets.Pages, settings.OcrEngine);
    private PositionContinuity _position = new(), _probe = new();
    private GameAssets? _world;
    private long _probeAt;
    private bool _confirming;
    private readonly OverlayStillness _still = new();
    private static readonly OverlayView Button = new(null, null, null, SettingsOnly: true);
    private (long Capture, long Window, int Width, int Height, PixelRect Content) _geometry;
    public bool NeedsUpdate => _still.Due(Environment.TickCount64);
    public bool Settling => _still.Waiting;
    private MapLocator? _locator;
    private MapLocator LocatorFor(GameAssets source) => source == assets
        ? _locator ??= source.OpenLocator(settings)
        : _alternateLocator ??= source.OpenLocator(settings);
    private string? _previous;
    private OverlayView? _anchor;
    private long _pageAt;

    public bool StillCurrent(Frame frame)
    {
        if (_geometry != (frame.CaptureId, frame.WindowId, frame.Width, frame.Height, frame.Content)) return false;
        if (_still.Ready(frame.Pixels, frame.Width, frame.Height, frame.Stride, Environment.TickCount64)) return true;
        _anchor = null;
        return false;
    }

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
            if (!mini || live is not { Page: "ap.world", Overlay: "" } || live.Pose != null && live.PoseCapture != frame.CaptureId ||
                live.Status is "nav.teleporting" or "nav.clickTeleport" or "nav.landing" or "nav.opening" or "nav.relocate")
            {
                ResetPose();
                return null;
            }
            var held = _pose.Read(Environment.TickCount64, live.PoseMs, live.Pose);
            return new(null, held.Point, live.HeadingDeg, Dim: held.Dim, Located: live.Pose != null);
        }
        _pose.Reset();
        var geometry = (frame.CaptureId, frame.WindowId, frame.Width, frame.Height, frame.Content);
        if (!large || _geometry != geometry) ClearAnchor();
        long now = Environment.TickCount64;
        bool ready = false;
        if (_anchor != null || _still.Waiting)
        {
            ready = _still.Ready(frame.Pixels, frame.Width, frame.Height, frame.Stride, now);
            if (!ready) _anchor = null;
            // Keep checking for a return to the world even if the scene never stops moving.
            if (now - _pageAt < (_anchor != null ? 2000 : 600))
            {
                if (!ready) return Button;
                if (_anchor != null) return _anchor;
            }
        }
        _pageAt = now;
        var scene = await _vision.ObserveAsync(frame, _previous, null, token).ConfigureAwait(false);
        _previous = scene.Page;
        var region = scene.Page is "ap.map" or "ap.region" ? OverlayRegion.Read(scene.Hits.Keys, scene.Overlay == "ap.teleport") : null;
        if (region == null) ClearAnchor();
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
        if (!large) return Button;
        if (region == "") DisplayAssets = previous;
        else if (region == alternate?.Atlas.Id) DisplayAssets = alternate;
        else if (region == assets.Atlas.Id) DisplayAssets = assets;
        else { ClearAnchor(); return Button; }
        if (DisplayAssets != previous) { ClearAnchor(); RegionChanging?.Invoke(); ready = false; }
        _geometry = geometry;
        if (!ready)
        {
            if (!_still.Waiting) _still.Ready(frame.Pixels, frame.Width, frame.Height, frame.Stride, now);
            return Button;
        }
        if (_anchor != null && _anchor.Detail == (scene.Overlay == "ap.teleport")) return _anchor;
        _anchor = null;
        var map = Locate();
        if (map == null && region == "" && alternate != null && scene.Hits.ContainsKey("mapSwitch"))
        {
            var first = DisplayAssets;
            DisplayAssets = first == assets ? alternate : assets;
            RegionChanging?.Invoke();
            map = Locate();
            if (map == null) DisplayAssets = first;
        }
        if (map == null) { ClearAnchor(); return Button; }
        return _anchor = new(map, null, null, scene.Overlay == "ap.teleport");

        MapFix? Locate()
        {
            if (DisplayAssets.MapPath == null) return null;
            return LocatorFor(DisplayAssets).LocateMap(frame, scene, token);
        }
    }

    private void ClearAnchor()
    {
        _still.Reset();
        _anchor = null;
    }

    public void Dispose()
    {
        ClearAnchor();
        _vision.Dispose(); _locator?.Dispose(); _alternateLocator?.Dispose();
    }
}
