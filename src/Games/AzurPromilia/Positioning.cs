using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

public enum LocationState { Observing, Measured, Unavailable }

/// <summary>Teleport markers on a map are destinations to click, never observations of the player's landing.</summary>
public sealed class Positioning(GameSession game)
{
    private bool _needMap = true;
    private bool _closing;
    private bool _confirmingTeleport;
    private bool _requestedDetail;
    private int _optionClicks;
    private int _optionScrolls;
    private string? _lastOptions;
    private KiboSite? _node;
    private bool _triedOtherLayer;
    private bool _checkedOrigin;
    private bool _openedRegions;
    private bool _pickedRegion;
    private int _selectorAttempts;
    private long _landingUntil;
    private long _teleportClickedAt;
    private long _detailSeenAt;
    private long _clickUntil;
    private int _registrationMisses;
    private readonly PositionContinuity _continuity = new();
    private int _pans;
    private Pixel? _priorTarget;
    private Pixel? _projected;
    private long _projectionSince;
    private long _projectionFrame;
    private bool _searchedAtlas;
    private int _stalledPans;
    private int _zoomAttempts;
    private int _teleportTries;
    private int _teleportClickTries;
    private int _dismissals;
    private int _mapCycles;
    private WorldPoint? _anchor;
    private Waypoint? _boss;
    private WorldPoint? _mapSeed;
    private WorldPoint? _recoveryFix;
    private long _recoveryFrame = -1;
    private long _recoveryAt;
    internal WorldPoint? RecoveryPoint { get; private set; }
    private long _lastAcceptedId = -1;

    public WorldPoint Position => _continuity.Position!.Value;
    public bool AwaitingDetail => _needMap && _anchor.HasValue;
    internal bool Teleported { get; private set; }
    internal TeleportRead ReadDetail
    {
        get
        {
            if (!AwaitingDetail || !_requestedDetail) return TeleportRead.None;
            if (_boss != null) return TeleportRead.Boss;
            return _confirmingTeleport ? TeleportRead.None : TeleportRead.Options;
        }
    }
    public bool InMap => _needMap || _closing;
    private bool KnownOverlap => _node?.Id == "tp:1010003";

    // The session sees loading frames before Observe can confirm that the map closed.
    internal bool WaitingForWorld(Scene scene) =>
        (_confirmingTeleport || _landingUntil != 0 && _continuity.Landing) &&
        scene.Overlay == null && !scene.Hits.ContainsKey("danger") &&
        (scene.Page is "ap.unknown" or "ap.loading" || scene.Page == "ap.world" && scene.MiniMap == null);

    public bool InTransit(long now) => _landingUntil > now && (_confirmingTeleport || _continuity.Landing);
    internal bool LandingExpired(long now) => now >= _landingUntil;
    public int Failures => _continuity.Failures;

    public void Reset(WorldPoint? anchor, WorldPoint? hint = null, Waypoint? departure = null, bool requireTeleport = false)
    {
        _needMap = true;
        _closing = _confirmingTeleport = _requestedDetail = _triedOtherLayer = false;
        _optionClicks = 0;
        _optionScrolls = 0;
        _lastOptions = null;
        _checkedOrigin = requireTeleport;
        Teleported = false;
        _openedRegions = _pickedRegion = false;
        _selectorAttempts = _stalledPans = _zoomAttempts = _teleportClickTries = 0;
        _landingUntil = _teleportClickedAt = _detailSeenAt = 0;
        _projected = _priorTarget = null;
        _searchedAtlas = false;
        _anchor = anchor;
        _boss = anchor != null && !string.IsNullOrWhiteSpace(departure?.BossName) ? departure : null;
        _node = _boss == null && anchor is { } pin ? game.TeleportAt(pin) : null;
        _mapSeed = hint;
        _recoveryFix = RecoveryPoint = null;
        _continuity.Reset();
        _registrationMisses = _pans = _dismissals = _teleportTries = _mapCycles = 0;
        _lastAcceptedId = -1;
        game.Navigation.Reset();
    }

    public LocationState Observe(Frame frame, Scene scene, RunContext run, CancellationToken token, bool tolerateMissing = false)
    {
        RecoveryPoint = null;
        if (game.Locator == null)
        {
            run.Status("atlas.required");
            return LocationState.Unavailable;
        }
        MiniFix? initial = null;
        // Starting at the selected node is common after a manual teleport or resuming a probe.
        if (!_checkedOrigin && _needMap && _anchor is { } origin && scene is { Page: "ap.world", Overlay: null })
        {
            _checkedOrigin = true;
            var local = game.Locator.LocateMini(frame, scene, null, true, token);
            if (local is { Ambiguous: false, Score: >= .60, Position: { } current } &&
                current.DistanceTo(_boss?.Position ?? origin) < 8 && game.IsCurrent(frame))
            {
                initial = local;
                _continuity.Reset(_boss?.Position ?? origin);
                _anchor = null;
                _needMap = false;
                _mapSeed = current;
                game.Navigation.Reset();
            }
        }
        if (_confirmingTeleport && scene.Overlay != "ap.teleport" && scene.Page is "ap.map" or "ap.region")
        {
            // A missed text detection on the map is not proof of a successful departure.
            if (run.NowMs - _teleportClickedAt < 1600) return LocationState.Observing;
            _confirmingTeleport = false;
            if (_teleportClickTries >= 3) return LocationState.Unavailable;
        }
        if (_confirmingTeleport && scene is { Page: "ap.world", Overlay: null, MiniMap: not null })
        {
            _confirmingTeleport = _needMap = _requestedDetail = false;
            Teleported = true;
            _mapSeed = _boss?.Position ?? _anchor;
            _anchor = null;
            _continuity.Reset(_mapSeed);
            game.Navigation.Reset();
            run.Status("nav.landing");
        }
        if (_needMap)
        {
            if (scene.Page is "ap.map" or "ap.region" && _anchor != null &&
                (scene.Overlay == null || scene.Overlay == "ap.teleport" && scene.Hits.ContainsKey("customMarker")))
            {
                if (scene.Hits.ContainsKey("customMarker"))
                {
                    if (_dismissals++ >= 3) return LocationState.Unavailable;
                    _requestedDetail = false;
                    _detailSeenAt = 0;
                    game.Key(run, scene, "menu", 650);
                    run.Status("nav.reselect");
                    return LocationState.Observing;
                }
                if (_requestedDetail && !_confirmingTeleport)
                {
                    if (!game.IsCurrent(frame)) return LocationState.Observing;
                    if (ReadDetail == TeleportRead.Options && scene.Interactions.Length > 0 &&
                        ChooseNode(scene, run)) return LocationState.Observing;
                    if (run.NowMs < _clickUntil) return LocationState.Observing;
                    _requestedDetail = false;
                    if (_boss == null)
                        run.Log.Add("nav.reselect", $"id={_node?.Id} rows={scene.Interactions.Length} nodes={scene.Interactions.Count(r => r.Node)} other={scene.Interactions.Count(r => r.Other)} choices={_optionClicks} scrolls={_optionScrolls}");
                    if (scene.Interactions.Any(r => r.Other) && (_optionScrolls > 0 || _optionClicks > 0 || KnownOverlap))
                    {
                        game.Key(run, scene, "menu", 450);
                        run.Status("nav.reselect");
                        return LocationState.Observing;
                    }
                }
                var wanted = "mapName." + game.TargetMap;
                var other = game.TargetMap == "felis" ? "mapName.sprout-valley" : "mapName.felis";
                bool selector = scene.Hits.ContainsKey("worldTitle") && !scene.Hits.ContainsKey("mapSwitch")
                    && !scene.Hits.ContainsKey("adventureMap")
                    && scene.Hits.ContainsKey(wanted) && scene.Hits.ContainsKey(other);
                if (selector && _selectorAttempts < 2 && scene.Hits.TryGetValue(wanted, out var region))
                {
                    // First try the label itself. Its illustration is directly above it on the world map.
                    var at = region.Center;
                    if (_selectorAttempts++ > 0) at = at with { Y = at.Y - (int)(frame.Height * .09) };
                    if (!frame.Content.Contains(at)) return LocationState.Unavailable;
                    game.Act(run, scene, new(InputKind.Click, From: at), 1800);
                    _pickedRegion = true;
                    _registrationMisses = 0;
                    run.Status("nav.pickRegion");
                    return LocationState.Observing;
                }
                if (_pans == 0 && !_openedRegions && !_pickedRegion && scene.Hits.ContainsKey(other) &&
                    !scene.Hits.ContainsKey(wanted) && game.Click(run, scene, "mapSwitch", 1250))
                {
                    _openedRegions = true;
                    _registrationMisses = 0;
                    run.Status("nav.openRegions");
                    return LocationState.Observing;
                }
            }
            if (scene.Overlay == "ap.teleport" && AwaitingDetail)
            {
                // Wait from the actual selection, not from the first successful OCR pass.
                if (_detailSeenAt == 0) _detailSeenAt = frame.CapturedMs;
                if (run.NowMs - _detailSeenAt < 350)
                    return LocationState.Observing;
                // A neighbouring marker may catch the click. Re-check the centred anchor after the panel animates.
                var view = game.CurrentMap ?? game.Locator.LocateMap(frame, scene, token);
                if (scene.Hits.ContainsKey("danger") || scene.Hits.ContainsKey("transportCost"))
                    return LocationState.Unavailable;
                if (!DepartureCheck.Matches(scene, view, frame.Content.Center, _anchor!.Value,
                        _boss?.BossName, _requestedDetail))
                {
                    if (_requestedDetail && run.NowMs < _clickUntil) return LocationState.Observing;
                    // Starting a retry while the previous target is still open must not trap the route.
                    if (_dismissals++ >= 2 || !game.IsCurrent(frame)) return LocationState.Unavailable;
                    _requestedDetail = false;
                    _detailSeenAt = 0;
                    run.Log.Add("nav.reselect", $"map={view != null} title={scene.Hits.ContainsKey("teleportTitle")} button={scene.Hits.ContainsKey("teleport")} offset={view?.Unproject(frame.Content.Center).DistanceTo(_anchor.Value):F1}");
                    game.Key(run, scene, "menu", 650);
                    return LocationState.Observing;
                }
                if (!_requestedDetail)
                {
                    _requestedDetail = true;
                    _clickUntil = run.NowMs + 2200;
                }
                if (_confirmingTeleport)
                {
                    // Wait briefly for the teleport overlay to close; if it stays open, the click missed—retry immediately.
                    if (run.NowMs - _teleportClickedAt < 1600) return LocationState.Observing;
                    _confirmingTeleport = false;
                    if (_teleportClickTries >= 3)
                    {
                        _requestedDetail = false;
                        run.Status("nav.unavailable");
                        return LocationState.Unavailable;
                    }
                    _clickUntil = run.NowMs + 1750;
                }
                if (!game.IsCurrent(frame)) return LocationState.Observing;
                if (scene.Hits.TryGetValue("teleport", out var teleportBox))
                {
                    var clickAt = teleportBox.Center;
                    game.Act(run, scene, new(InputKind.Click, From: clickAt), 550);
                    _confirmingTeleport = true;
                    _teleportClickedAt = run.NowMs;
                    _landingUntil = _teleportClickedAt + 35000;
                    _teleportClickTries++;
                    run.Log.Add("nav.clickTeleport",
                        $"try={_teleportClickTries} hit={teleportBox.X},{teleportBox.Y},{teleportBox.Width}x{teleportBox.Height} click={clickAt.X},{clickAt.Y} frame={frame.Width}x{frame.Height} content={frame.Content.X},{frame.Content.Y},{frame.Content.Width}x{frame.Content.Height}");
                    return LocationState.Observing;
                }
                if (run.NowMs < _clickUntil) return LocationState.Observing;
                _requestedDetail = false;
                run.Status("nav.unavailable");
                return LocationState.Unavailable;
            }
            if (scene.Page is not ("ap.map" or "ap.region"))
            {
                var move = game.Navigation.Go(game, scene, "ap.map", run);
                if (move != NavigationState.Unavailable) return LocationState.Observing;
                // A hidden shortcut need not disable a visible mini-map.
                if (scene.Page == "ap.world" && _anchor == null && scene.MiniMap != null)
                    _needMap = false;
                else return LocationState.Unavailable;
            }
            else return Register(frame, scene, run, token);
        }
        if (scene.Page != "ap.world")
        {
            var move = game.Navigation.Go(game, scene, "ap.world", run);
            return move == NavigationState.Unavailable ? LocationState.Unavailable : LocationState.Observing;
        }
        _closing = false;
        if (frame.Sequence != scene.FrameId || !game.IsCurrent(frame)) return LocationState.Observing;
        // A static observation remains valid, but cannot prove the effect of a command issued from it.
        if (_lastAcceptedId == scene.FrameId)
            return run.LastCommandFrame == scene.FrameId ? LocationState.Observing : LocationState.Measured;
        var seed = _continuity.Position ?? _mapSeed;
        var fix = initial ?? game.Locator.LocateMini(frame, scene, seed, _continuity.Wide || seed == null, token);
        // A stale map seed can keep the local search on the wrong terrain after an interruption.
        if (_mapCycles > 0 && !_searchedAtlas && seed != null && _continuity.Wide && fix?.Position == null && !_continuity.Landing)
        {
            _searchedAtlas = true;
            fix = game.Locator.LocateMini(frame, scene, null, true, token);
            if (fix?.Position is { } candidate && _continuity.Position == null) _mapSeed = candidate;
        }
        token.ThrowIfCancellationRequested();
        if (!game.IsCurrent(frame)) return LocationState.Observing;
        var check = _continuity.Check(scene, frame.CapturedMs, frame.CaptureId, game.Discontinuity,
            fix, game.Settings.MoveMetersPerSecond, tolerateMissing);
        if (check == PositionCheck.Accept)
        {
            _recoveryFix = null;
            _lastAcceptedId = scene.FrameId;
            _mapCycles = 0;
            run.Measure(Position, fix!.Score);
            return LocationState.Measured;
        }
        if (check == PositionCheck.Wait)
        {
            if (_continuity.Landing) run.Status("nav.landing");
            return LocationState.Observing;
        }
        run.Update(run.Live with { Status = fix?.Ambiguous == true ? "nav.ambiguous" : "nav.searching",
            Pose = null, Confidence = fix?.Score ?? 0, Prediction = null });
        if (check == PositionCheck.Missing)
        {
            if (_recoveryFix is { } point && frame.Sequence > _recoveryFrame &&
                frame.CapturedMs - _recoveryAt is >= 0 and <= 3500 && _continuity.Wide &&
                fix == null && scene is { Flying: true, Overlay: null, InCombat: false, MiniMap: not null })
                RecoveryPoint = point;
            return LocationState.Observing;
        }
        _recoveryFix = null;
        run.Log.Add("nav.relocate", $"cycle={++_mapCycles} mini={scene.MiniMap?.Width} score={fix?.Score:F2} ambiguous={fix?.Ambiguous} flying={scene.Flying}");
        if (_mapCycles >= 4) return LocationState.Unavailable;
        _mapSeed = _continuity.Position ?? _mapSeed;
        _searchedAtlas = false;
        _continuity.RecheckAfterMap();
        _lastAcceptedId = -1;
        _needMap = true;
        _registrationMisses = _pans = 0;
        _triedOtherLayer = false;
        game.Navigation.Reset();
        return LocationState.Observing;
    }

    private bool ChooseNode(Scene scene, RunContext run)
    {
        var rows = scene.Interactions;
        // Re-read the list if a click missed. A fading label alone cannot authorize a second click.
        if (_optionClicks > 0 && (_optionClicks >= 2 || run.NowMs - _detailSeenAt < 1000 ||
            !rows.Any(row => row.Other))) return false;
        var option = InteractionRows.Node(rows, _node?.Label.Split('·')[0], KnownOverlap);
        if (option != null)
        {
            game.Act(run, scene, new(InputKind.Click, From: option.Bounds.Center), 500);
            _optionClicks++;
            _detailSeenAt = run.NowMs;
            _clickUntil = run.NowMs + 2200;
            run.Log.Add("nav.chooseNode", $"id={_node?.Id} rows={rows.Length} at={option.Bounds.Center}");
            run.Status("nav.chooseNode");
            return true;
        }
        if (_optionClicks > 0 || !InteractionRows.CanScroll(rows) || _optionScrolls >= 3) return false;
        var labels = string.Join('|', rows.Select(r => r.Text));
        if (labels == _lastOptions) return false;
        _lastOptions = labels;
        _optionScrolls++;
        game.Act(run, scene, new(InputKind.Scroll, From: rows[0].Bounds.Center, Value: -120), 400);
        _clickUntil = run.NowMs + 1500;
        run.Status("nav.findNode");
        return true;
    }

    private LocationState Register(Frame frame, Scene scene, RunContext run, CancellationToken token)
    {
        run.Status("nav.registering");
        var fix = game.CurrentMap ?? game.Locator!.LocateMap(frame, scene, token);
        token.ThrowIfCancellationRequested();
        if (fix == null)
        {
            _projected = null;
            if (++_registrationMisses < 2) return LocationState.Observing;
            if (_anchor != null && _pans == 0 && !_openedRegions && !_pickedRegion &&
                !scene.Hits.ContainsKey("mapName." + game.TargetMap) && game.Click(run, scene, "mapSwitch", 1250))
            {
                _openedRegions = true;
                _registrationMisses = 0;
                run.Status("nav.openRegions");
                return LocationState.Observing;
            }
            if (!_triedOtherLayer && scene.Page == "ap.map" && scene.Hits.ContainsKey("region"))
            {
                _triedOtherLayer = true;
                _registrationMisses = 0;
                game.Navigation.Go(game, scene, "ap.region", run);
                return LocationState.Observing;
            }
            if (_anchor != null) return LocationState.Unavailable;
            // Return to the measured local terrain when the map has no distinctive features.
            _needMap = false;
            _closing = true;
            game.Navigation.Reset();
            return LocationState.Observing;
        }

        if (_anchor is { } anchor)
        {
            var target = fix.Project(anchor);
            var box = fix.Viewport.Intersect(frame.Content);
            if (box.Width < 40 || box.Height < 40) return LocationState.Unavailable;
            int pad = Math.Clamp((int)Math.Round(frame.Content.Height / 30d), 12, Math.Min(box.Width, box.Height) / 3);
            var safe = new PixelRect(box.X + pad, box.Y + pad, box.Width - 2 * pad, box.Height - 2 * pad);
            if (!safe.Contains(target))
            {
                _projected = null;
                if (++_pans > 12) return LocationState.Unavailable;
                bool stalled = _priorTarget is { } prior && Math.Abs(prior.X - target.X) < 28 &&
                    Math.Abs(prior.Y - target.Y) < 28;
                _stalledPans = stalled ? _stalledPans + 1 : 0;
                _priorTarget = target;
                if (_stalledPans >= 3)
                {
                    if (++_zoomAttempts > 2) return LocationState.Unavailable;
                    game.Act(run, scene, new(InputKind.Scroll, From: safe.Center, Value: -240), 900);
                    _priorTarget = null;
                    _stalledPans = 0;
                    run.Status("nav.panning");
                    return LocationState.Observing;
                }
                var (start, end) = Geometry.MapPan(safe, target, _stalledPans);
                // Allow map pan inertia to settle before re-projecting and clicking the teleport icon.
                game.Act(run, scene, new(InputKind.Drag, DurationMs: 320, From: start, To: end), 900);
                run.Status("nav.panning");
                return LocationState.Observing;
            }
            // Panning and zooming can continue well after the drag input ends.
            if (_projected != null && _projectionFrame == frame.Sequence && run.NowMs - _projectionSince < 800)
                return LocationState.Observing;
            _projectionFrame = frame.Sequence;
            var previous = _projected;
            _projected = target;
            if (previous == null) _projectionSince = run.NowMs;
            if (previous is not { } priorPixel || !Geometry.Settled(priorPixel, target, frame.Content.Height))
                return run.NowMs - _projectionSince < 3500 ? LocationState.Observing : LocationState.Unavailable;
            _projected = null;
            if (!game.IsCurrent(frame)) return LocationState.Observing;
            if (Geometry.MapSelection(target, safe, frame.Content.Height, _teleportTries) is not { } hit)
                return LocationState.Unavailable;
            _detailSeenAt = run.NowMs;
            game.Act(run, scene, new(InputKind.Click, From: hit), 550);
            _teleportTries++;
            _optionClicks = 0;
            _optionScrolls = 0;
            _lastOptions = null;
            run.Log.Add("nav.selectAnchor", $"try={_teleportTries} project={target.X},{target.Y} click={hit.X},{hit.Y} inliers={fix.Inliers}");
            _requestedDetail = true;
            _clickUntil = run.NowMs + 2200;
            run.Status("nav.selectAnchor");
            return LocationState.Observing;
        }
        if (fix.Position is { } player)
        {
            if (_mapCycles > 0 && !_continuity.Landing && _mapSeed is { } last &&
                player.DistanceTo(last) <= 36 && game.Locator!.TerrainScore(player) < 50)
            {
                _recoveryFix = player;
                _recoveryFrame = frame.Sequence;
                _recoveryAt = frame.CapturedMs;
            }
            _mapSeed = player;
            if (!_continuity.Landing) run.Measure(player, fix.Score);
        }
        _needMap = false;
        _closing = true;
        game.Navigation.Reset();
        return LocationState.Observing;
    }
}
