using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

/// <summary>Shared page observation and interruption handling. No plugin owns capture or physical input.</summary>
public sealed partial class GameSession : IDisposable
{
    private readonly string? _modelRoot;
    private readonly GameVision _vision;
    private readonly DeliveryPopup _delivery = new();
    private readonly MenuReturn _menu = new();
    private readonly Func<DeviceStatus> _device;
    private readonly Action<string> _startClient;
    private readonly Func<Scene, InputAction?>? _combat;
    private long _afterFrame = -1;
    private long _waitUntil;
    private long _missingSince;
    private long _lastLaunch;
    private long _obscuredAt;
    private int _escapeStep;
    private long _lastWindow;
    private long _captureId;
    private bool _lostFocus;
    private string? _previousPage;
    private string? _block;
    private bool _disengaged;
    private bool _recovering;
    internal int MinimumSettleMs { get; private set; }

    public Settings Settings { get; }
    internal TurnCalibration Calibration { get; }
    internal FlightSpeed Speed { get; }
    internal FlightHud Hud { get; }
    public string TargetMap { get; }
    private readonly KiboSite[] _teleports;
    private readonly double _metersPerPixel;

    internal KiboSite? TeleportAt(WorldPoint point) => _teleports.FirstOrDefault(n =>
        point.DistanceTo(new(n.X * _metersPerPixel, n.Y * _metersPerPixel)) <= 1);
    public PageNavigation Navigation { get; }
    public NavMeshPack? NavMesh { get; }
    public MapLocator? Locator { get; }
    internal PatrolScanner? Scanner { get; }
    public MapFix? CurrentMap { get; private set; }
    public int Discontinuity { get; private set; }
    public string? BlockedReason { get; private set; }
    internal bool Foreground => _device().Foreground;
    public bool IsCurrent(Frame frame) => _device().CaptureId == frame.CaptureId;

    public GameSession(Settings settings, GameAssets assets, ReadText text,
        Func<DeviceStatus> device, Action<string> startClient, bool needMap,
        Func<Scene, InputAction?>? combat = null, TurnCalibration? calibration = null,
        FlightSpeed? speed = null, Func<bool>? sprint = null)
    {
        _modelRoot = assets.ModelRoot;
        Settings = settings;
        Calibration = calibration ?? new(settings.TurnProfile());
        Speed = speed ?? new();
        Hud = new(text, settings.GameLocale, Speed, sprint);
        TargetMap = assets.Atlas.Id;
        _teleports = assets.Teleports;
        _metersPerPixel = assets.Atlas.MetersPerPixel;
        _device = device;
        _startClient = startClient;
        _combat = combat;
        NavMesh = assets.NavMesh;
        Navigation = new(assets.Pages, settings);
        _vision = new GameVision(assets.VisualRoot, settings.GameLocale, text, assets.ModelRoot, assets.Pages, settings.OcrEngine);
        if (needMap && assets.MapPath != null)
        {
            Locator = assets.OpenLocator(settings);
            Scanner = new PatrolScanner(assets.Atlas, 1 / settings.MiniPixelsPerMeter, assets.ModelRoot, settings.ReviewMeters,
                read: text, locale: settings.GameLocale);
        }
    }

    public void Reset()
    {
        ClearBossEvidence();
        _party = default;
        _missingSlots = 0;
        _wipeUntil = _reviveUntil = 0;
        SpecialSeen = false;
        _lastWatch = -1;
        _battleStart = 0;
        Scanner?.Reset();
        _delivery.Reset();
        _menu.Reset();
        _waitUntil = _missingSince = _obscuredAt = _lastWindow = 0;
        _afterFrame = -1;
        _escapeStep = 0;
        _previousPage = _block = null;
        BlockedReason = null;
        _disengaged = _recovering = false;
        Navigation.Reset();
        Discontinuity++;
    }

    public void Act(RunContext run, Scene scene, InputAction action, int settleMs)
    {
        if (action.Kind is InputKind.Click or InputKind.Scroll)
            settleMs = Math.Max(MinimumSettleMs, settleMs);
        run.Send(action);
        _afterFrame = scene.FrameId;
        _waitUntil = run.NowMs + settleMs;
    }

    public void Key(RunContext run, Scene scene, string binding, int settleMs = 320) =>
        Act(run, scene, new(InputKind.Tap, Settings.Bindings[binding], 60), settleMs);

    public bool Click(RunContext run, Scene scene, string hit, int settleMs = 320)
    {
        if (!scene.Hits.TryGetValue(hit, out var area)) return false;
        Act(run, scene, new(InputKind.Click, From: area.Center), settleMs);
        return true;
    }

    private void Interrupt(RunContext run, string reason)
    {
        if (reason != "farm.fighting")
        {
            _missingSlots = 0;
            ClearBossEvidence();
        }
        if (!_disengaged)
        {
            run.Release();
            Discontinuity++;
            _disengaged = true;
        }
        run.Update(run.Live with { Status = reason, Pose = null, HeadingDeg = null, CameraDeg = null,
            Confidence = 0, Prediction = null, Rejoin = null });
    }

    private void Lost(RunContext run, CancellationToken cancel)
    {
        var device = _device();
        Interrupt(run, device.State);
        _missingSince = _missingSince == 0 ? run.NowMs : _missingSince;
        _afterFrame = -1;
        _waitUntil = 0;
        _previousPage = null;
        if (Settings.AutoRestart && device.State == "device.missing" && Settings.GameExe.Length > 0 &&
            run.NowMs - _missingSince >= 15000 && (_lastLaunch == 0 || run.NowMs - _lastLaunch > 120000))
        {
            cancel.ThrowIfCancellationRequested();
            _lastLaunch = run.NowMs;
            try
            {
                _startClient(Settings.GameExe);
                run.Log.Add("session.restart");
            }
            catch (InvalidOperationException ex) when (ex.Message == "device.clientRunning")
            {
                run.Log.Add("device.clientRunning");
            }
            catch (Exception ex)
            {
                run.Log.Add("session.restartFailed", ex.GetType().Name);
            }
        }
    }

    public async ValueTask<Scene?> ObserveAsync(Frame? frame, RunContext run, CancellationToken cancel,
        bool awaitingReward = false, bool acceptTeleport = false, bool lookForInteraction = false, bool seekMap = false,
        bool inTransit = false, bool bossDetail = false, string? homeTarget = null, bool pendingCard = false,
        bool pendingHatchResult = false, bool insideMill = false, bool insideHatch = false, bool returningFromHarvest = false,
        bool identifyingBuilding = false, Positioning? position = null)
    {
        BlockedReason = null;
        MinimumSettleMs = homeTarget is "ap.mill" or "ap.hatch" ? 1000 : 0;
        if (frame == null)
        {
            Lost(run, cancel);
            return null;
        }
        var device = _device();
        if (!device.Foreground && Settings.Device.Input is
            { Keyboard: InputChannel.SendInput, Click: InputChannel.SendInput, Turn: InputChannel.SendInput })
        {
            _lostFocus = true;
            Interrupt(run, "device.focus");
            return null;
        }
        if (_lostFocus || _lastWindow != frame.WindowId || _captureId != frame.CaptureId || _missingSince != 0)
        {
            Reset();
            _lastWindow = frame.WindowId;
            _captureId = frame.CaptureId;
            _lostFocus = false;
        }
        long now = run.NowMs;
        if (now < _waitUntil) return null;
        // A static window is a valid observation. It cannot confirm a change caused by a later command.
        if (frame.Sequence == _afterFrame && now - _waitUntil < 800) return null;
        seekMap |= position?.InMap == true;
        acceptTeleport |= position?.AwaitingDetail == true;
        string? target = homeTarget ?? (lookForInteraction ? "ap.interact" : Navigation.Goal ?? (seekMap ? "ap.map" : null));
        var scene = await _vision.ObserveAsync(frame, _previousPage, target, cancel,
            position?.ReadDetail ?? (bossDetail ? TeleportRead.Boss : acceptTeleport ? TeleportRead.Options : TeleportRead.None),
            _wipeUntil > now || _reviveClicks > 0).ConfigureAwait(false);
        CurrentMap = null;
        if (seekMap && scene is { Page: "ap.unknown", Overlay: null } && Locator != null)
        {
            CurrentMap = Locator.LocateMap(frame, scene, cancel);
            if (CurrentMap != null) scene = scene with { Page = "ap.map" };
        }
        cancel.ThrowIfCancellationRequested();
        if (!IsCurrent(frame)) return null;
        _previousPage = scene.Page;
        if (_block != (scene.Overlay ?? scene.Page) || scene.InCombat) _block = null;
        run.Update(run.Live with { Page = scene.Page, Overlay = scene.Overlay ?? "",
            HeadingDeg = scene.HeadingDeg, CameraDeg = scene.CameraDeg,
            Mounted = scene.Mounted, Flying = scene.Flying });
        var delivery = _delivery.Observe(scene, frame.Content, run.NowMs, out var blank);
        if (delivery != DeliveryPopup.Decision.Other)
        {
            Interrupt(run, delivery == DeliveryPopup.Decision.Review ? "session.needsReview" :
                scene.Overlay == "ap.subscription" ? "session.subscription" : "session.receipt");
            _recovering = true;
            _waitUntil = run.NowMs + 260;
            if (delivery == DeliveryPopup.Decision.Close && _device().Foreground && IsCurrent(frame))
            {
                Act(run, scene, new(InputKind.Click, From: blank), 950);
                _delivery.Clicked(run.NowMs);
            }
            return null;
        }
        if (_fightMs > 0 && WatchBattle(frame, scene, run, cancel)) return null;
        if (scene.InCombat)
        {
            Interrupt(run, "session.battle");
            _recovering = true;
            if (_combat?.Invoke(scene) is { } action) Act(run, scene, action, 100);
            return null;
        }
        var menu = Locator == null ? MenuReturn.Action.Continue : _menu.Check(scene, run.NowMs);
        if (menu != MenuReturn.Action.Continue)
        {
            Interrupt(run, menu == MenuReturn.Action.Review ? "nav.menuBlocked" : "nav.exitMenu");
            _recovering = true;
            if (menu == MenuReturn.Action.Escape) Key(run, scene, "menu", 550);
            else if (menu == MenuReturn.Action.Review && _menu.Exhausted) BlockedReason = "nav.menuBlocked";
            else _waitUntil = run.NowMs + (menu == MenuReturn.Action.Review ? 600 : 110);
            return null;
        }
        if (_recovering)
        {
            Navigation.Reset();
            _recovering = false;
            run.Log.Add("session.reacquire");
        }
        bool hatchResult = pendingHatchResult && scene.Hits.ContainsKey("resultClose") && scene.Hits.ContainsKey("resultTools");
        if (insideHatch && HomeSchedule.WaitForNest(scene.Page, scene.Overlay, scene.Transition, hatchResult))
        {
            if (run.Live.Status != "hatch.recheck")
                run.Log.Add("hatch.view", $"{scene.Page} / {scene.Overlay ?? "-"} / {string.Join(',', scene.Hits.Keys.Take(12))}");
            run.Status("hatch.recheck");
            _waitUntil = run.NowMs + 350;
            return null;
        }
        if (position?.WaitingForWorld(scene) == true)
        {
            Interrupt(run, "nav.teleporting");
            if (position.LandingExpired(run.NowMs)) BlockedReason = "nav.locationFailed";
            _waitUntil = run.NowMs + 180;
            return null;
        }
        if (scene.Transition && scene.Overlay == null && !hatchResult)
        {
            Interrupt(run, "session.loading");
            _waitUntil = now + 180;
            return null;
        }
        // The teleport panel fades into artwork without a loading label. Do not send Escape into the transition.
        if (inTransit && (scene.Overlay == "ap.teleport" || scene is { Page: "ap.unknown", Overlay: null }))
        {
            Interrupt(run, "nav.teleporting");
            _waitUntil = run.NowMs + 180;
            return null;
        }
        // A temporary OCR miss must not invalidate an in-flight submission or trigger Escape.
        if (identifyingBuilding && scene is { Page: "ap.unknown", Overlay: null } && !scene.Hits.ContainsKey("danger")) return scene;
        if (homeTarget == "ap.smelt" && MillView.ShouldWait(scene.Page, scene.Overlay, false))
        {
            run.Status("smelt.recheck");
            _waitUntil = now + 350;
            return null;
        }
        if (insideMill && MillView.ShouldWait(scene.Page, scene.Overlay, awaitingReward))
        {
            if (run.Live.Status != "mill.recheck")
                run.Log.Add("mill.view", $"{scene.Page} / {scene.Overlay ?? "-"} / {string.Join(',', scene.Hits.Keys.Take(12))}");
            run.Status("mill.recheck");
            _waitUntil = run.NowMs + 350;
            return null;
        }
        // Harvest backs out one layer at a time instead of clicking a popup's close or dismiss hit.
        bool accepted = (returningFromHarvest && scene.Overlay is null or "ap.settlement" or "ap.blocker" && !scene.Hits.ContainsKey("danger")) ||
                        (pendingCard && scene.Overlay == "ap.cost" && scene.Hits.ContainsKey("confirmCard")) ||
                        (hatchResult && scene.Overlay is null or "ap.blocker" or "ap.settlement") ||
                        (scene.Overlay == "ap.teleport" && acceptTeleport) ||
                        (scene.Overlay == "ap.settlement" && awaitingReward);
        if (!accepted && (scene.Overlay != null || scene.Page == "ap.unknown"))
        {
            if (pendingCard || pendingHatchResult)
            {
                run.Status("session.needsReview");
                _waitUntil = now + 280;
                return null;
            }
            Obstruction(scene, run);
            return null;
        }
        _block = null;
        _disengaged = false;
        _escapeStep = 0;
        _obscuredAt = 0;
        return scene;
    }

    private void Obstruction(Scene scene, RunContext run)
    {
        string top = scene.Overlay ?? scene.Page;
        Interrupt(run, "session.obscured");
        if (_block != top)
        {
            _block = top;
            _obscuredAt = run.NowMs;
            _escapeStep = 0;
        }
        // Dangerous prompts never share the generic confirmation or blank-area action.
        bool danger = top == "ap.cost" || scene.Hits.ContainsKey("danger");
        if (danger)
        {
            run.Status("session.protected");
            if (_escapeStep == 0 && Click(run, scene, "close", 750)) _escapeStep++;
            return;
        }
        if (top == "ap.reconnect" && scene.Hits.ContainsKey("reconnect"))
        {
            if (_escapeStep >= 4)
            {
                BlockedReason = "session.reconnectFailed";
                return;
            }
            run.Status("session.reconnecting");
            if (Click(run, scene, "reconnect", 4000)) _escapeStep++;
            return;
        }
        if (run.NowMs - _obscuredAt < 700) return;
        while (_escapeStep < 3)
        {
            switch (_escapeStep++)
            {
                case 0:
                    if (Click(run, scene, "close", 600)) return;
                    if (top is "ap.blocker" or "ap.settlement" && Click(run, scene, "dismiss", 600)) return;
                    break;
                case 1:
                    if (Click(run, scene, "safeBlank", 650)) return;
                    break;
                case 2:
                    Key(run, scene, "menu", 850);
                    return;
            }
        }
        // Still on the same obstruction after the last action and its observation window.
        BlockedReason = "session.blocked";
    }

    public void Dispose()
    {
        _watch?.Dispose();
        try { Scanner?.Dispose(); }
        finally
        {
            _vision.Dispose();
            Locator?.Dispose();
        }
    }
}
