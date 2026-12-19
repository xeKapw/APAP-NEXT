using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

public sealed partial class GameSession
{
    private (int Dots, int Band)? _previousBar;
    private WorldPoint? _watchedBoss;
    private BossReading? _lastBoss;
    private long _seenAt, _sampleAt;
    private bool _bossFought, _bossLocked, _triedLock;
    private long _observeBossAfter;
    private WorldPoint[] _sites = [];
    private WorldPoint? _defeated;
    public bool BossInView { get; private set; }
    public WorldPoint? TakeDefeat()
    {
        var site = _defeated;
        _defeated = null;
        return site;
    }
    private BossReviewClock _reviewClock;
    private long _reviewUntil;
    private long _lockCheckAfter;
    private int _faceTurns;
    private Waypoint? _station;

    public void WatchStation(Waypoint anchor, WorldPoint? boss, long observeAfter = 0)
    {
        if (!ReferenceEquals(_station, anchor) || _watchedBoss != boss || observeAfter != _observeBossAfter)
            ClearBossEvidence();
        _station = anchor;
        _watchedBoss = boss;
        _observeBossAfter = observeAfter;
    }

    private void ClearBossEvidence()
    {
        _lastBoss = null;
        _previousBar = null;
        _bossFought = _bossLocked = _triedLock = BossInView = false;
        _defeated = null;
        _reviewClock = default;
        _reviewUntil = _lockCheckAfter = 0;
        _faceTurns = 0;
        _sampleAt = _seenAt = 0;
    }

    private void ReviewBoss(BossReading? current, Frame frame, Scene scene, RunContext run, bool visible,
        CancellationToken cancel)
    {
        if (!_watchedBoss.HasValue || scene.MiniMap == null || scene.Mounted || scene.Transition)
        {
            ClearBossEvidence();
            return;
        }
        long now = frame.CapturedMs;
        if (_reviewUntil != 0 && run.NowMs >= _reviewUntil)
        {
            run.Log.Add("farm.bossLost");
            ClearBossEvidence();
            if (!current.HasValue) return;
        }
        if (now <= _sampleAt) return;
        if (_sampleAt != 0 && now - _sampleAt > 1200) ClearBossEvidence();
        long elapsed = now - _sampleAt;
        _sampleAt = now;
        if (current is { } bar)
        {
            _reviewClock = default;
            _reviewUntil = _lockCheckAfter = 0;
            _faceTurns = 0;
            if (_lastBoss is { } previous && bar.Dots < previous.Dots && previous.Dots >= 2 &&
                previous.Ratio is < .15 && bar.Ratio is > .5)
                run.Log.Add("farm.bossShift");
            _bossFought |= scene.InCombat;
            _lastBoss = bar;
            _seenAt = now;
            return;
        }
        if (_lastBoss is not { } last) return;
        bool eligible = _bossFought && last.Ratio.HasValue;
        int required = BossOutcome.ClearTime(last.Dots, last.Ratio);
        long remaining = required + 3800 - (now - _seenAt);
        bool expired = remaining <= 0;
        if (!expired && eligible && !scene.InCombat && _reviewUntil == 0)
        {
            _reviewUntil = run.NowMs + remaining;
            run.Release();
        }
        var marks = !expired && eligible && visible && !scene.InCombat ? _vision.ReadCombat(frame) : null;
        if (marks is { Combo: true, Locked: false } && _reviewClock.ClearMs > 0)
            run.Log.Add("farm.stillCombo");
        _reviewClock.Advance(elapsed, visible && (!eligible || marks.HasValue), scene.InCombat,
            marks?.Locked == true, marks?.Combo == true);
        if (marks is { Locked: true } || _lockCheckAfter != 0 && (scene.InCombat || marks is { Combo: true }))
        {
            run.Log.Add(marks is { Locked: true } ? "farm.stillLocked" : "farm.targetFound");
            ClearBossEvidence();
            return;
        }
        if (!expired && _reviewClock.ClearMs < required) return;
        if (!expired && eligible && !BossOutcome.Terminal(last.Dots, last.Ratio))
        {
            if (marks == null) return;
            if (_lockCheckAfter == 0)
            {
                FaceAndCheck(frame, scene, run, cancel);
                return;
            }
            if (frame.CapturedMs < _lockCheckAfter || frame.Sequence == _afterFrame) return;
        }
        bool candidate = !expired && BossOutcome.MayReview(last.Dots, last.Ratio, _bossFought,
            visible && marks.HasValue, scene.InCombat, _reviewClock.ClearMs, _lockCheckAfter != 0);
        WorldPoint? defeated = null;
        if (candidate && _bossLocked && _party.Alive && _watchedBoss is { } site && _station is { Station: { } area } anchor &&
            MeasureFence(frame, scene, site, run, cancel).HasValue && run.Live.Pose is { } here &&
            area.AtBoss(anchor.Position, here, site, _sites) && run.NowMs < _reviewUntil)
            defeated = site;
        if (defeated == null) run.Log.Add(candidate ? "farm.bossPending" : "farm.bossLost");
        ClearBossEvidence();
        _defeated = defeated;
    }

    private void FaceAndCheck(Frame frame, Scene scene, RunContext run, CancellationToken cancel)
    {
        if (_watchedBoss is not { } boss || _station is not { Station: { } area } anchor) return;
        var fix = Locator?.LocateMini(frame, scene, boss, false, cancel);
        if (fix?.Position is not { } position || fix.Ambiguous || !IsCurrent(frame) || run.NowMs >= _reviewUntil) return;
        if (!area.AtBoss(anchor.Position, position, boss, _sites)) return;
        cancel.ThrowIfCancellationRequested();
        if (!FaceBoss(scene, run, position, boss, ref _faceTurns)) return;
        Act(run, scene, new(InputKind.Click, "middle", 60, frame.Content.Center), 330);
        _lockCheckAfter = run.NowMs + 330;
        run.Log.Add("farm.relock");
    }

    private bool FaceBoss(Scene scene, RunContext run, WorldPoint position, WorldPoint boss, ref int turns)
    {
        if (position.DistanceTo(boss) >= 1.5)
        {
            if (scene.CameraDeg is not { } camera) return false;
            double yaw = Geometry.Turn(camera, Geometry.Bearing(position, boss));
            if (Math.Abs(yaw) > 10)
            {
                if (turns >= 3) return false;
                turns++;
                Act(run, scene, new(InputKind.Turn, Value: Geometry.TurnPixels(yaw, Calibration.PixelsPerDegree)), 190);
                return false;
            }
        }
        return true;
    }

    public void ProbeBoss(Frame frame, Scene scene, RunContext run, WorldPoint position, ref int turns,
        bool probe, CancellationToken cancel)
    {
        if (_watchedBoss is not { } boss || scene.Mounted || scene.Transition || !IsCurrent(frame)) return;
        cancel.ThrowIfCancellationRequested();
        if (!FaceBoss(scene, run, position, boss, ref turns) || !probe) return;
        if (!BossBar.SkillHudVisible(frame) || _vision.ReadCombat(frame) is not { Combo: false } marks) return;
        cancel.ThrowIfCancellationRequested();
        if (!IsCurrent(frame)) return;
        if (marks.Locked)
        {
            if (!BossInView) return;
            Act(run, scene, new(InputKind.Click, From: frame.Content.Center), _delay);
            run.Log.Add("farm.engage");
            return;
        }
        LockTarget(frame, scene, run);
    }

    private void LockTarget(Frame frame, Scene scene, RunContext run)
    {
        Act(run, scene, new(InputKind.Click, "middle", 60, frame.Content.Center), 330);
        run.Log.Add("farm.acquire");
    }

    private bool AcquireInBattle(Frame frame, Scene scene, RunContext run, CancellationToken cancel)
    {
        if (!BossInView || !_bossFought || _bossLocked || _watchedBoss is not { } site ||
            _station is not { Station: { } area } anchor || _vision.ReadCombat(frame) is not { } marks) return false;
        // A command cannot supply lock evidence. Only a visible star in combat can.
        _bossLocked = marks.Locked;
        if (_bossLocked || marks.Combo || _triedLock) return false;
        _triedLock = true;
        if (!MeasureFence(frame, scene, site, run, cancel).HasValue || run.Live.Pose is not { } here ||
            !area.AtBoss(anchor.Position, here, site, _sites)) return false;
        cancel.ThrowIfCancellationRequested();
        LockTarget(frame, scene, run);
        return true;
    }

    private DiscoveryVision? _watch;
    private long _battleStart, _lastWatch = -1;
    private readonly BattleSequence _sequence = new();
    private string[] _axis = ["attack"];
    private int _delay, _cooldown;
    private int _fightMs;
    public bool SpecialSeen { get; private set; }
    public string? BattleError { get; private set; }

    public void EnableBattleWatch(Job job, WorldPoint[] sites)
    {
        _sites = sites;
        _retryAfter = job.DeathRetryCount;
        _fightMs = job.FightSeconds * 1000;
        _axis = job.Smart ? ["E","attack","Q","attack","R","attack"] : job.Axis ?? _axis;
        _delay = job.Smart ? 300 : job.Delay;
        _cooldown = (job.Smart ? 5 : job.Cooldown) * 1000;
        _watch = DiscoveryVision.Open(_modelRoot);
        if (_watch == null) BattleError = "discovery.disabled";
    }

    public double? MeasureFence(Frame frame, Scene scene, WorldPoint center, RunContext run, CancellationToken cancel)
    {
        var fix = Locator?.LocateMini(frame, scene, center, false, cancel);
        if (fix?.Position is not { } pos || fix.Ambiguous || !IsCurrent(frame)) return null;
        run.Measure(pos, fix.Score);
        return pos.DistanceTo(center);
    }

    private bool WatchBattle(Frame frame, Scene scene, RunContext run, CancellationToken cancel)
    {
        if (_watch == null) return false;
        bool world = scene is { Page: "ap.world", Overlay: null };
        if (world && scene.MiniMap is { } mini && _lastWatch != frame.Sequence)
        {
            _lastWatch = frame.Sequence;
            var special = _watch.Observe(frame, mini).FirstOrDefault(hit => hit.Kind == DiscoveryVision.Special);
            if (special.Kind == DiscoveryVision.Special)
            {
                ClearBossEvidence();
                SpecialSeen = true;
                run.Release();
                run.Status("farm.special");
                run.Log.Add("farm.special");
                WorldPoint? position = null;
                try
                {
                    var fix = Locator?.LocateMini(frame, scene, run.Live.Pose, false, cancel);
                    if (fix is { Position: { } here, Ambiguous: false, Score: >= .43 } && IsCurrent(frame))
                    {
                        position = here;
                        run.Measure(here, fix.Score);
                    }
                }
                catch (Exception ex) when (ex is OpenCvSharp.OpenCVException or ArgumentException or IOException)
                { run.Log.Add("discovery.failed", ex.GetType().Name); }
                Scanner?.Encounter(frame, mini, special, position, run);
                return true;
            }
        }
        var hp = world && _watchedBoss.HasValue && frame.CapturedMs >= _observeBossAfter ? BossBar.Read(frame) : null;
        bool visible = world && scene.MiniMap != null && !scene.Mounted && BossBar.SkillHudVisible(frame);
        if (WatchParty(frame, scene, run, cancel, visible, hp.HasValue)) return true;
        if (!world)
        {
            ClearBossEvidence();
            return false;
        }
        if (_wipeUntil == 0) ReviewBoss(hp, frame, scene, run, visible, cancel);
        BossInView = hp.HasValue && visible && !scene.Transition;
        if (_defeated.HasValue)
        {
            _battleStart = 0;
            run.Release();
            return true;
        }
        if (hp is { } reading)
        {
            int band = reading.Ratio switch { null => 0, < .03 => 1, _ => 2 };
            if (_previousBar != (reading.Dots, band))
            {
                string logKey = band switch { 0 => "farm.barUnknown", 1 => "farm.barLow", _ => "farm.bossBar" };
                string detail = reading.Ratio is double ratio ? $"{reading.Dots} · {ratio:P1}" : reading.Dots.ToString();
                run.Log.Add(logKey, detail);
                _previousBar = (reading.Dots, band);
            }
        }
        if (!scene.InCombat && !hp.HasValue) _previousBar = null;
        // A cracked bar or a short last segment can drop the generic enemy contour mid-fight.
        bool continuing = _battleStart != 0 && _bossFought && hp is { Dots: > 0, Ratio: > 0 } && visible;
        if (!scene.InCombat && !continuing && _reviewUntil > run.NowMs)
        {
            run.Status("farm.checkBoss");
            _waitUntil = Math.Max(_waitUntil, run.NowMs + 220);
            return true;
        }
        if (!scene.InCombat && !continuing)
        {
            if (_battleStart != 0) run.Log.Add("farm.leave");
            _battleStart = 0;
            return false;
        }
        Interrupt(run, "farm.fighting");
        _recovering = true;
        if (_battleStart == 0)
        {
            run.Log.Add("farm.enter");
            _sequence.Restart();
            _battleStart = run.NowMs;
        }
        if (run.NowMs - _battleStart >= _fightMs)
        {
            BattleError = "farm.timeout";
            return true;
        }
        if (AcquireInBattle(frame, scene, run, cancel)) return true;
        cancel.ThrowIfCancellationRequested();
        if (!scene.Mounted && scene.MiniMap != null && IsCurrent(frame) && _sequence.Next(_axis, run.NowMs, _delay, _cooldown) is { } key)
        {
            var action = key == "attack" ? new InputAction(InputKind.Click, From: frame.Content.Center)
                : new InputAction(InputKind.Tap, key, 60);
            Act(run, scene, action, _delay);
            if (key is "1" or "2" or "3" or "4") run.MarkPulse();
        }
        return true;
    }
}
