using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

// One uninterrupted, stationary observation. Never resume ownership of a marker after a pause.
internal sealed class FlightPin(GameSession game, FlightTerrain terrain, WorldPoint start,
    double? desired, long started, PinVision vision, bool waitForClear = false, bool initial = false)
{
    private enum Phase { Brake, Open, Select, Create, Close, Read, Reopen, Pick, Delete, Exit }
    private Phase _phase;
    private readonly List<int> _ranges = [];
    private readonly List<string> _readers = [];
    private readonly List<WorldPoint> _tried = [];
    private long _next = started + 550, _lastFrame = -1, _mapUntil;
    private int _attempts, _closes;
    private long _submittedAt, _readUntil, _panelUntil;
    private int _missingFrames, _ambiguousFrames;
    private bool _retriedCreate, _checkedTracking;
    private Pixel _createAt;
    private bool _seen, _deleted, _inPlace;
    private Phase? _exitFrom;
    private string _detail = "";
    internal string Progress => $"phase={_exitFrom ?? _phase} clicks={_tried.Count} reads={_ranges.Count}/{_attempts} " +
        $"seen={_seen} absent={_missingFrames} ambiguous={_ambiguousFrames} retry={_retriedCreate} " +
        $"ranges=[{string.Join(',', _ranges)}] ocr=[{string.Join(',', _readers)}] {_detail}";
    private WorldPoint _player = start, _pin;
    private Pixel _picked;
    private double _height, _error;
    public bool Outstanding { get; private set; }
    private long _verifyUntil;
    public double? Measured { get; private set; }
    internal long RangeMs { get; private set; }
    internal bool Busy { get; private set; }
    internal bool Deferred { get; private set; }
    internal bool InPlace => _inPlace;
    public WorldPoint Player => _player;
    public bool OnMap => _phase is not (Phase.Brake or Phase.Read);
    // Unknown frames do not advance _next, so this grace cannot renew itself.
    internal bool WaitingForHud(long now) => _phase is Phase.Read or Phase.Reopen && now - _next < 1050;

    private bool Click(Frame frame, Scene scene, RunContext run, Pixel pixel, Phase next)
    {
        if (!frame.Content.Contains(pixel) || !game.Foreground || !game.IsCurrent(frame)) return false;
        game.Act(run, scene, new(InputKind.Click, From: pixel), 650);
        if (next is Phase.Create or Phase.Delete) _panelUntil = run.NowMs + 1600;
        _phase = next;
        return true;
    }

    private static bool Safe(Frame frame, MapFix fix, Pixel click)
    {
        var r = fix.Viewport.Intersect(frame.Content);
        int margin = Math.Max(18, frame.Content.Height / 24);
        return new PixelRect(r.X + margin, r.Y + margin, r.Width - 2 * margin, r.Height - 2 * margin)
            .Contains(click) && click.X < frame.Content.Right - frame.Content.Height * .48;
    }

    // Return true once finished. Absence of evidence only cancels this correction.
    public async ValueTask<bool> Advance(Frame frame, Scene scene, RunContext run, CancellationToken token)
    {
        long now = run.NowMs;
        if (now - started > 22000 || !game.Foreground || scene.InCombat || scene.Hits.ContainsKey("danger") ||
            scene.Hits.ContainsKey("transportCost")) return true;
        if (now < _next || _lastFrame == frame.Sequence) return false;
        _lastFrame = frame.Sequence;
        run.Status("nav.pinMeasure");
        bool world = scene.Page == "ap.world" && scene.Overlay == null;
        bool map = scene.Page is "ap.map" or "ap.region";
        bool marker = map && scene.Overlay is (null or "ap.marker") && !scene.Layers.Contains("ap.teleport") &&
            !scene.Hits.ContainsKey("teleport") && !scene.Hits.ContainsKey("teleportTitle");
        if (!world && !map) return true;
        switch (_phase)
        {
            case Phase.Brake:
                if (!world || !scene.Flying) return true;
                if (vision.Find(frame, inspectFoot: true) is not { Width: 0 })
                {
                    Busy = true;
                    return true;
                }
                // Update the measured position once after braking, before hiding the mini-map.
                if (game.Locator!.LocateMini(frame, scene, _player, token: token) is
                    { Ambiguous: false, Score: >= .40, Position: { } stopped })
                {
                    double drift = terrain.Distance(stopped, _player);
                    _detail = $"brakeDrift={drift:F1}";
                    if (drift > 4) return true;
                    _player = stopped;
                    if (initial && !terrain.PinCandidates(stopped, null, initial: true).Any())
                    {
                        Deferred = true;
                        return true;
                    }
                    // The flag's surface may be overhead. The player needs an independent lower bound.
                    if (terrain.Floor(stopped) == null) return true;
                }
                else return true;
                _phase = Phase.Open;
                goto case Phase.Open;
            case Phase.Open:
            case Phase.Reopen:
                if (_phase == Phase.Reopen && world && !scene.Flying && WaitingForHud(now)) return false;
                if (!world || !scene.Flying || !game.IsCurrent(frame) || !game.Foreground) return true;
                game.Key(run, scene, "map", 850);
                _mapUntil = run.NowMs + 1900;
                _phase = _phase == Phase.Open ? Phase.Select : Phase.Pick;
                return false;
            case Phase.Select:
            case Phase.Pick:
                {
                    bool picking = _phase == Phase.Pick;
                    if (world && now < _mapUntil) return false;
                    if (!map || scene.Overlay != null || scene.Hits.ContainsKey("customMarker") ||
                        scene.Hits.ContainsKey("pinCreate") || scene.Hits.ContainsKey("pinTracked") ||
                        scene.Hits.ContainsKey("pinDelete"))
                        return Exit();
                    var fix = game.CurrentMap ?? game.Locator!.LocateMap(frame, scene, token);
                    _detail = $"matches={fix?.Inliers} arrow={fix?.Position != null} " +
                        $"centerOffset={fix?.Unproject(frame.Content.Center).DistanceTo(_player):F2}";
                    if (fix is not { Inliers: >= 10 }) return now < _mapUntil ? false : Exit();
                    if (!game.IsCurrent(frame)) return true;
                    if (picking)
                    {
                        var pixel = fix.Project(_pin);
                        if (!Safe(frame, fix, pixel) ||
                            !Click(frame, scene, run, pixel, Phase.Delete)) return Exit();
                        _picked = pixel;
                        return false;
                    }
                    var center = fix.Project(_player);
                    foreach (var (candidate, pad, inPlace) in terrain.PinCandidates(_player, desired, initial))
                    {
                        var pixel = terrain.PinPixel(fix, frame.Content.Center, candidate, inPlace);
                        if (!Safe(frame, fix, pixel) ||
                            (!inPlace && double.Hypot(pixel.X - center.X, pixel.Y - center.Y) < frame.Content.Height * .022) ||
                            _tried.Any(p => terrain.Distance(p, candidate) < 5)) continue;
                        // The actual click is quantized. Use its inverse projection, not the ideal pad centre.
                        _pin = fix.Unproject(pixel);
                        _error = 1 + terrain.Distance(_pin, candidate);
                        if (_error > 2 || terrain.PinAt(terrain.CellAt(_pin)) is not { } check ||
                            check.Water != pad.Water || Math.Abs(check.Height - pad.Height) > .6) continue;
                        _height = check.Height;
                        _inPlace = inPlace;
                        _tried.Add(_pin);
                        if (!Click(frame, scene, run, pixel, Phase.Create)) return Exit();
                        run.Log.Add("nav.pinSelect", $"{_detail} click={pixel.X},{pixel.Y} inPlace={inPlace} " +
                            $"water={check.Water} Z={_height:F1} d={terrain.Distance(_player, _pin):F1}");
                        return false;
                    }
                    return Exit();
                }
            case Phase.Create:
                if (!map) return true;
                _detail = Panel(scene);
                if (marker && scene.Hits.TryGetValue("pinCreate", out var create) &&
                    !scene.Hits.ContainsKey("pinDelete") && !scene.Hits.ContainsKey("pinTracked"))
                {
                    Outstanding = Click(frame, scene, run, create.Center, Phase.Close);
                    if (!Outstanding) return Exit();
                    _createAt = create.Center;
                    _submittedAt = run.NowMs;
                    run.Log.Add("nav.pinPlaced", $"XY={_pin.X:F1},{_pin.Y:F1} Z={_height:F1} d={terrain.Distance(_player, _pin):F1} inPlace={_inPlace}");
                    return false;
                }
                // The marker heading can appear before its buttons. Wait for a fresh reading.
                if (marker && now < _panelUntil && !scene.Hits.ContainsKey("pinDelete") &&
                    !scene.Hits.ContainsKey("pinTracked")) return false;
                // Some map scales let the player icon absorb the click. Only retry on an empty map.
                if (_inPlace && _tried.Count == 1 && scene.Overlay == null &&
                    !scene.Hits.ContainsKey("customMarker") && !scene.Hits.ContainsKey("pinDelete") &&
                    !scene.Hits.ContainsKey("pinTracked") && !scene.Hits.ContainsKey("teleport"))
                {
                    _phase = Phase.Select;
                    _next = now + 350;
                    return false;
                }
                if (_tried.Count < 4 && (scene.Overlay is "ap.teleport" or "ap.marker" || scene.Hits.ContainsKey("customMarker")))
                {
                    game.Key(run, scene, "menu", 550);
                    _phase = Phase.Select;
                    return false;
                }
                return Exit();
            case Phase.Close:
            case Phase.Exit:
                if (map)
                {
                    // Do not dismiss a still-open create panel immediately. Retry only
                    // the same button on a second fresh observation of that panel.
                    if (_phase == Phase.Close && !_checkedTracking && marker &&
                        scene.Hits.TryGetValue("pinCreate", out var pending) &&
                        !scene.Hits.ContainsKey("pinTracked") && !scene.Hits.ContainsKey("pinDelete"))
                    {
                        if (now - _submittedAt < 1300) return false;
                        if (!_retriedCreate && pending.Contains(_createAt) &&
                            Click(frame, scene, run, pending.Center, Phase.Close))
                        {
                            _retriedCreate = true;
                            _submittedAt = run.NowMs;
                            run.Log.Add("nav.pinRetry", "createPanel");
                            return false;
                        }
                    }
                    if (++_closes > 4) return true;
                    game.Key(run, scene, "menu", 620);
                    return false;
                }
                if (_phase == Phase.Exit)
                {
                    if (_deleted && _seen && scene.Flying && vision.Find(frame, inspectFoot: true) is { Width: 0 })
                    {
                        Outstanding = false;
                        run.Log.Add("nav.pinCleared");
                    }
                    // A still-rendering HUD must not invalidate the rest of a long run.
                    // Wait only for visual confirmation. Never issue another delete.
                    else if (waitForClear && _deleted && _seen)
                    {
                        if (_verifyUntil == 0) _verifyUntil = now + 1200;
                        if (now < _verifyUntil) { _next = now + 150; return false; }
                    }
                    return true;
                }
                _phase = Phase.Read;
                _detail = "";
                _next = now + 350;
                _readUntil = _next + 2000;
                return false;
            case Phase.Read:
                {
                    if (!world) return true;
                    if (!scene.Flying) return !WaitingForHud(now);
                    var box = vision.Find(frame, inspectFoot: _inPlace && _missingFrames > 0);
                    if (box is not { Width: > 0 })
                    {
                        if (box == null) _ambiguousFrames++;
                        else _missingFrames++;
                        _next = run.NowMs + 180;
                        // A missing HUD marker is not an OCR attempt. Let the tracker
                        // appear and re-check its map panel once without placing a second pin.
                        if (now < _readUntil) return false;
                        if (!_seen && (!_inPlace || _ambiguousFrames != 0)) return true;
                    }
                    if (box is { Width: > 0 } crop)
                    {
                        int meters;
                        string engine;
                        try { (meters, engine) = await vision.ReadAsync(frame, crop, token).ConfigureAwait(false); }
                        catch (Exception ex) when (ex is OpenCvSharp.OpenCVException or IOException or TimeoutException)
                        {
                            meters = 0;
                            engine = ex.GetType().Name;
                        }
                        token.ThrowIfCancellationRequested();
                        if (!game.IsCurrent(frame)) return true;
                        _seen = true;
                        _attempts++;
                        _readers.Add(meters > 0 ? engine : $"{engine}-miss");
                        if (meters > 0)
                        {
                            _ranges.Add(meters);
                            RangeMs = frame.CapturedMs;
                        }
                    }
                    _next = run.NowMs + 150;
                    var range = Altitude.Consensus(_ranges);
                    if (_attempts < 4 && range == null && box is { Width: > 0 }) return false;
                    if (range is { } r && terrain.Floor(_player) is { } floor)
                    {
                        double d = terrain.Distance(_player, _pin);
                        Measured = Altitude.Resolve(_height, d, r, _error, floor);
                        // A verified flat footprint can also bound a low hover, even though
                        // the sign of a very small vertical offset is indeterminate.
                        if (Measured == null && terrain.PinAt(terrain.CellAt(_player)) is { } pad &&
                            Math.Abs(pad.Height - floor) <= .6 &&
                            Altitude.NearGround(pad.Height, _height, d, r, _error))
                            Measured = pad.Height;
                        run.Log.Add("nav.pinRange", $"r={r:F1} d={d:F1} floor={floor:F1} Z={Measured:F1} estimate={desired:F1}");
                    }
                    // An OCR failure does not establish ownership or prevent panel verification.
                    if (!Outstanding) return true;
                    _phase = Phase.Reopen;
                    return false;
                }
            case Phase.Delete:
                {
                    // Opening the marker panel leaves the map centred on the player. Re-register
                    // the pixel actually selected, including for a nearby alternate landing pad.
                    _detail = Panel(scene);
                    if (!marker || !Outstanding || scene.Hits.ContainsKey("pinCreate")) return Exit();
                    if (!scene.Hits.TryGetValue("pinDelete", out var delete) || !scene.Hits.ContainsKey("pinTracked"))
                        return now < _panelUntil ? false : Exit();
                    var fix = game.CurrentMap ?? game.Locator!.LocateMap(frame, scene, token);
                    bool same = terrain.SamePin(fix, _picked, _pin, out var offset);
                    _detail += $" matches={fix?.Inliers} pick={_picked.X},{_picked.Y} pinOffset={offset:F1}";
                    if (!same || fix == null || !Safe(frame, fix, _picked)) return Exit();
                    // Without a HUD sighting require a tighter positional match on both
                    // visits. A second tracked-panel visit cannot prove deletion via HUD.
                    if (!_seen && (!_inPlace || offset is not <= 1 || _ambiguousFrames != 0)) return Exit();
                    if (!_seen && !_checkedTracking)
                    {
                        // Creation was followed by an exact tracked-pin match. Give the
                        // HUD one fresh map round-trip, retaining the original ownership.
                        _checkedTracking = true;
                        _closes = 0;
                        _phase = Phase.Close;
                        run.Log.Add("nav.pinRetry", "trackedPanel");
                        return false;
                    }
                    _detail += $" deleteAt={delete.Center.X},{delete.Center.Y}";
                    _deleted = Click(frame, scene, run, delete.Center, Phase.Exit);
                    if (!_deleted) return Exit();
                    run.Log.Add("nav.pinDelete", _detail);
                    return false;
                }
            default: return true;
        }

        static string Panel(Scene s) => $"page={s.Page} overlay={s.Overlay ?? "-"} " +
            $"create={s.Hits.ContainsKey("pinCreate")} tracked={s.Hits.ContainsKey("pinTracked")} delete={s.Hits.ContainsKey("pinDelete")}";
        bool Exit() { _exitFrom = _phase; _phase = Phase.Exit; return false; }
    }
}
