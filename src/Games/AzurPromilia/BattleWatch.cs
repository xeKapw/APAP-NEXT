using Apap.Core;
using Apap.Games.AzurPromilia.Farm;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

public sealed partial class GameSession
{
    private (int Dots, int Band)? _previousBar;
    private WorldPoint? _watchedBoss;
    private BossReading? _lastBoss;
    private BossPhase _bossPhase;
    private BossContact _bossContact;
    private long _seenAt, _sampleAt;
    private bool _bossFought, _bossLocked;
    private long _lockMissing, _retryLockAt, _measuredAt;
    private int _relockTurns;
    private long _phaseUntil;
    private bool _multiSeen;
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
        if (anchor.Station == null) throw new DataError("farm.badZone");
        ReturningFromMob = false;
        if (!ReferenceEquals(_station, anchor) || _watchedBoss != boss || observeAfter != _observeBossAfter)
            ClearBossEvidence();
        _station = anchor;
        _watchedBoss = boss;
        _observeBossAfter = observeAfter;
    }

    private void ClearBossEvidence(bool keepPhase = false, bool keepContact = false)
    {
        _lastBoss = null;
        if (!keepPhase)
        {
            _bossPhase = default;
            _multiSeen = false;
            _phaseUntil = 0;
        }
        if (!keepContact) _bossContact = default;
        _previousBar = null;
        _bossFought = _bossLocked = BossInView = false;
        _lockMissing = _retryLockAt = _measuredAt = 0;
        _relockTurns = 0;
        _defeated = null;
        _reviewClock = default;
        _reviewUntil = _lockCheckAfter = 0;
        _faceTurns = 0;
        _sampleAt = _seenAt = 0;
    }

    private (bool Locked, bool Combo)? BossMarks(Frame frame)
    {
        // A missing native template is not a negative observation. The shared
        // 1080p star can veto an unlock or kill without re-running the template.
        if (_vision.ReadCombat(frame) is not { } marks) return null;
        return (marks.Locked || FarmView.Prepare(frame) && FarmView.Locked, marks.Combo);
    }

    private void SuspendBossReview(RunContext run)
    {
        if (_sampleAt == 0) return;
        run.Release();
        ResetApproach();
        // A brief unknown overlay at the last hit must not erase the fight.
        // Reset the clear clock so hidden frames cannot prove a defeat.
        if (_bossFought && _bossLocked && !_bossPhase.AwaitingRefill &&
            _lastBoss is { } last && BossOutcome.Terminal(last.Dots, last.Ratio) && _measuredAt != 0 && run.NowMs - _measuredAt <= 1600 && !_sequence.WatchingHud)
        {
            _reviewClock = default;
            _reviewUntil = _lockCheckAfter = 0;
            return;
        }
        ClearBossEvidence(keepPhase: true, keepContact: true);
    }

    private void ReviewBoss(BossReading? current, Frame frame, Scene scene, RunContext run, bool visible,
        CancellationToken cancel)
    {
        if (!_watchedBoss.HasValue || scene.MiniMap == null || scene.Mounted || scene.Transition)
        {
            ClearBossEvidence(keepPhase: _watchedBoss.HasValue && !scene.Mounted && !scene.Transition);
            return;
        }
        long now = frame.CapturedMs;
        if (_reviewUntil != 0 && run.NowMs >= _reviewUntil)
        {
            run.Log.Add("farm.bossLost");
            ClearBossEvidence(keepPhase: true);
            if (!current.HasValue) return;
        }
        if (now <= _sampleAt) return;
        if (_sampleAt != 0 && now - _sampleAt > 1200)
            ClearBossEvidence(keepPhase: true, keepContact: _bossContact.Recent(now));
        var previous = _seenAt == _sampleAt ? _lastBoss : null;
        long elapsed = now - _sampleAt;
        _sampleAt = now;
        if (current is { } bar)
        {
            _reviewClock = default;
            _reviewUntil = _lockCheckAfter = 0;
            _faceTurns = 0;
            if (!_bossFought && !scene.InCombat && _battleStart != 0 && visible && bar.Ratio is > 0 &&
                (_bossContact.CanResume(now, bar) || bar.Dots > 0 || FarmView.Prepare(frame) && FarmView.Locked))
            {
                // A fresh measured strip restores the rotation. AcquireInBattle
                // still needs a new star before this fight can count as a kill.
                _bossFought = true;
                run.Log.Add("farm.bossResumed", $"hp={bar.Ratio:P1}");
            }
            _bossFought |= scene.InCombat;
            if (_bossFought && visible) _bossContact.Observe(now, bar, _bossLocked);
            _multiSeen |= bar.Dots >= 2;
            if (_bossPhase.ObserveStation(previous, bar))
            {
                _phaseUntil = now + 12000;
                run.Log.Add("farm.bossShift");
            }
            else if (!_multiSeen && previous is { Ratio: > .50 and < .65 } && bar.Ratio is > .35 and <= .50)
                _phaseUntil = now + 8000;
            bool bridge = _lastBoss is { } measured && _measuredAt != 0 &&
                BossOutcome.KeepFinalFill(measured, bar, now - _measuredAt);
            if (!bridge)
            {
                _lastBoss = bar;
                _measuredAt = bar.Ratio.HasValue ? now : 0;
            }
            _seenAt = now;
            return;
        }
        if (_lastBoss is not { } last) return;
        // A pip-only final sample still deserves a facing and lock check.
        // MayReview continues to require measured HP for a kill.
        bool eligible = _bossFought && (last.Ratio.HasValue || last.Dots > 0 && _bossLocked);
        int required = BossOutcome.ClearTime(last.Dots, last.Ratio);
        long remaining = required + 3800 - (now - _seenAt);
        bool expired = remaining <= 0;
        if (!expired && eligible && !scene.InCombat && _reviewUntil == 0)
        {
            _reviewUntil = run.NowMs + remaining;
            run.Release();
        }
        var marks = !expired && eligible && visible && !scene.InCombat ? BossMarks(frame) : null;
        if (marks is { Combo: true, Locked: false } && _reviewClock.ClearMs > 0)
            run.Log.Add("farm.stillCombo");
        _reviewClock.Advance(elapsed, visible && (!eligible || marks.HasValue), scene.InCombat,
            marks?.Locked == true, marks?.Combo == true);
        if (marks is { Locked: true } || _lockCheckAfter != 0 && (scene.InCombat || marks is { Combo: true }))
        {
            run.Log.Add(marks is { Locked: true } ? "farm.stillLocked" : "farm.targetFound");
            ClearBossEvidence(keepPhase: true, keepContact: _bossContact.Recent(now));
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
        bool candidate = !expired && !_bossPhase.AwaitingRefill && BossOutcome.MayReview(last.Dots, last.Ratio, _bossFought,
            visible && marks.HasValue, scene.InCombat, _reviewClock.ClearMs, _lockCheckAfter != 0);
        WorldPoint? defeated = null;
        if (candidate && _bossLocked && _party.Alive && !CheckingPartial &&
            _watchedBoss is { } site && _station is { Station: { } area } anchor &&
            MeasureFence(frame, scene, site, run, cancel).HasValue && run.Live.Pose is { } here &&
            area.AtBoss(anchor.Position, here, site, _sites) && run.NowMs < _reviewUntil)
            defeated = site;
        if (defeated == null) run.Log.Add(candidate ? "farm.bossPending" : "farm.bossLost");
        ClearBossEvidence(keepPhase: defeated == null);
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

    public bool CheckSpawn(Frame frame, Scene scene, RunContext run, WorldPoint site, ref int turns,
        CancellationToken cancel)
    {
        if (!Foreground || !IsCurrent(frame) || scene.Mounted || scene.Transition || scene.MiniMap == null)
            return false;
        if (BossBar.Read(frame, bossSite: true) is { Ratio: > 0 }) return true;
        if (!scene.InCombat && turns < 3 && MeasureFence(frame, scene, site, run, cancel).HasValue &&
            run.Live.Pose is { } here && Foreground && IsCurrent(frame))
            FaceBoss(scene, run, here, site, ref turns);
        return false;
    }

    public void ProbeBoss(Frame frame, Scene scene, RunContext run, WorldPoint position, ref int turns,
        bool probe, CancellationToken cancel)
    {
        if (_watchedBoss is not { } boss || scene.Mounted || scene.Transition || !IsCurrent(frame)) return;
        cancel.ThrowIfCancellationRequested();
        if (!FaceBoss(scene, run, position, boss, ref turns) || !probe) return;
        if (!BossBar.SkillHudVisible(frame) || BossMarks(frame) is not { Combo: false } marks) return;
        cancel.ThrowIfCancellationRequested();
        if (!IsCurrent(frame)) return;
        if (marks.Locked)
        {
            if (!BossInView) return;
            Act(run, scene, Settings.Bindings.CombatPress("attack", 80), _delay);
            run.Log.Add("farm.engage");
            return;
        }
        LockTarget(frame, scene, run);
    }

    private DiscoveryVision? _watch;
    private long _battleStart, _lastWatch = -1;
    private readonly BattleSequence _sequence = new();
    private BattlePlan? _plan;
    private long _lastTarget, _nextBarAt, _lastDecision = -1, _probeAfter, _lookAt;
    private int _lookStep;
    private int _delay;
    public bool InStationBattle => _station != null && (_battleStart != 0 || _pullUntil != 0 || _rescanUntil != 0);
    public bool WatchingStation => _station != null;
    public bool EngagedOrdinary => _sawMobBar || _rescanUntil != 0;
    internal bool CanRefreshGround => !ReturningFromMob && !InStationBattle && _lookStep == 0 && _watchedBoss == null &&
        _station?.Station?.Mode != "boss" && _wipeUntil == 0 && _reviveUntil == 0;
    public bool Patrolling { private get; set; }
    public bool SpecialSeen { get; private set; }
    public string? BattleError { get; private set; }

    public void EnableBattleWatch(Job job, WorldPoint[] sites, Route route)
    {
        _sites = sites;
        _battleFences = route.Fences;
        // A mixed station borrows a one-point route without the departure pin.
        // Its line has already configured both combat styles from the real route.
        if (route.Purpose != RoutePurpose.Mixed) _retryAfter = job.DeathRetryCount;
        _plan = new BattlePlan(job, route.V92Profile, route.Purpose == RoutePurpose.Mixed, route.FarmOptions?.Rotation);
        _delay = _plan.Delay;
        _ = FarmView;
        if (FarmScan != null) return;
        _watch = DiscoveryVision.Open(_modelRoot);
        if (_watch == null) BattleError = "discovery.disabled";
    }

    public void EndStation(bool returning = false)
    {
        ReturningFromMob = returning && OrdinaryStation;
        if (!ReturningFromMob) ResetWalkingLock();
        ResetApproach();
        _party.CancelPartial();
        Patrolling = false;
        _battleStart = _nextBarAt = _lastTarget = _lookAt = 0;
        _probeAfter = _releaseUntil;
        _relock.Reset(clearCooldown: true);
        _lookStep = 0;
        _sequence.Restart();
        _station = null;
        _watchedBoss = null;
        ClearBossEvidence();
    }

    // While patrolling only a positive lock takes control from movement.
    public bool ProbeOrdinary(Frame frame, Scene scene, RunContext run, CancellationToken cancel)
    {
        if (_station?.Station is not { Mode: not "boss" } || _watchedBoss.HasValue || scene.Mounted ||
            scene.MiniMap == null || !BossBar.SkillHudVisible(frame)) return false;
        long now = run.NowMs;
        if (now < _lookAt || now < _probeAfter) return _rescanUntil != 0 || !Patrolling && _lookStep != 0;
        if (frame.Sequence == _lastDecision || _rescanUntil == 0 && BossBar.Read(frame) != null) return false;
        _lastDecision = frame.Sequence;
        bool locked = ConfirmFarmLock(frame);
        cancel.ThrowIfCancellationRequested();
        if (!IsCurrent(frame)) return true;
        if (locked)
        {
            _lookStep = 0;
            _probeAfter = now + 1350;
            BeginPull(run);
            return true;
        }
        if (_lookStep == 0)
        {
            _lookStep = 1;
            _lookAt = now + 150;
            Act(run, scene, new(InputKind.Press, "middle", 55), 0);
            return _rescanUntil != 0 || !Patrolling;
        }
        if (_lookStep == 1)
        {
            _lookStep = 2;
            _lookAt += 180;
            return _rescanUntil != 0 || !Patrolling;
        }
        _lookStep = 0;
        if (_rescanUntil != 0 && ++_rescanAttempt < 3)
        {
            TurnForRescan();
            return true;
        }
        _probeAfter = _lookAt + 1020;
        return false;
    }

    public double? MeasureFence(Frame frame, Scene scene, WorldPoint center, RunContext run, CancellationToken cancel)
    {
        var fix = Locator?.LocateMini(frame, scene, InStationBattle ? run.Live.Pose ?? center : center, false, cancel);
        if (fix?.Position is not { } pos || fix.Ambiguous || !IsCurrent(frame)) return null;
        run.Measure(pos, fix.Score);
        return pos.DistanceTo(center);
    }

    private bool WatchBattle(Frame frame, Scene scene, RunContext run, CancellationToken cancel)
    {
        if (_watch == null && FarmScan == null) return false;
        bool world = scene is { Page: "ap.world", Overlay: null };
        if (_watch != null && (!world || !scene.MiniMap.HasValue)) FarmView.ResetVotes();
        if (_watch != null && world && scene.MiniMap is { } mini && _lastWatch != frame.Sequence && FarmView.Prepare(frame))
        {
            _lastWatch = frame.Sequence;
            var pins = _watch.Observe(frame, mini, specialOnly: true);
            IconHit? pin = pins.Length == 0 ? null : pins.MaxBy(h => h.Score);
            if (FarmView.Watch(pin, frame.CapturedMs) is { Detected: true } hit)
            {
                var special = pin ?? new IconHit(DiscoveryVision.Special, hit.OffsetX, hit.OffsetY, hit.Confidence, true);
                ClearBossEvidence();
                SpecialSeen = true;
                run.Release();
                run.Status("farm.special");
                run.Log.Add("farm.special", $"proof={hit.Evidence} score={hit.Confidence:F4} frame={frame.Sequence}");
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
        var hp = world && _watchedBoss.HasValue && frame.CapturedMs >= _observeBossAfter ? BossBar.Read(frame, bossSite: true) : null;
        bool visible = world && scene.MiniMap != null && !scene.Mounted && BossBar.SkillHudVisible(frame);
        SkillReadiness? observed = null;
        if (visible && _battleStart != 0 && _sequence.WatchingHud && FarmView.Prepare(frame) && FarmView.Frame1080 is { } hudImage)
        {
            observed = SkillIcons.Read(hudImage);
            visible = observed.Value.HudVisible;
        }
        if (_battleStart != 0 && _sequence.WatchingHud)
        {
            visible = _sequence.ConfirmHud(visible && observed.HasValue, frame.CapturedMs);
            if (visible && _sequence.HudVisible(frame.CapturedMs, run.NowMs))
            {
                _absentBars = 0;
                _lastTarget = run.NowMs;
            }
        }
        if (!visible || scene.Transition)
        {
            _farmView?.ResetRing();
            _lowMobAt = null;
            _farmView?.ForgetSliver();
        }
        bool panel = visible && _battleStart != 0 && _watchedBoss.HasValue && frame.CapturedMs >= _observeBossAfter &&
            hp?.Ratio == null && !scene.Transition && BossBar.HasPanel(frame);
        if (panel) hp ??= new BossReading(_lastBoss?.Dots ?? 0, null);
        if (WatchParty(frame, scene, run, cancel, visible, hp.HasValue)) return true;
        if (ReturningFromMob || OrdinaryStation && (run.NowMs < _releaseUntil || _walkingLock.Pending))
        {
            if (!world || scene.Transition) return false;
            return ReviewWalkingLock(frame, scene, run, cancel, visible);
        }
        // Party recovery and rare sightings stay live en route. Only a confirmed
        // station owns the lock, boss evidence and attack sequence.
        if (_station == null || _plan == null) return false;
        if (!visible && _battleStart != 0 && !scene.Mounted && !scene.Transition &&
            scene is { Page: "ap.world" or "ap.unknown", Overlay: null or "ap.unknown" } &&
            !scene.Hits.ContainsKey("danger") && _sequence.AwaitingHud(frame.CapturedMs, run.NowMs))
        {
            if (_watchedBoss.HasValue && !scene.Mounted)
            {
                _bossContact.WaitForSkill(frame.CapturedMs);
                SuspendBossReview(run);
            }
            _lastTarget = run.NowMs;
            run.Status("farmShiny.waitHud");
            return true;
        }
        // During a brief unknown overlay keep navigation idle and release
        // inputs. Real dialogs, loading, recovery and long gaps use the
        // regular interruption path and discard the contact.
        if ((!world || scene.MiniMap == null) && _watchedBoss.HasValue && _battleStart != 0 &&
            scene is { Page: "ap.world" or "ap.unknown", Overlay: null or "ap.unknown" } &&
            !scene.Mounted && !scene.Hits.ContainsKey("danger") && _wipeUntil == 0 &&
            _bossContact.Recent(frame.CapturedMs) && _bossContact.Recent(run.NowMs))
        {
            _lastTarget = run.NowMs;
            SuspendBossReview(run);
            run.Status("farm.checkBoss");
            return true;
        }
        if (!world)
        {
            StopStep(run);
            ResetApproach();
            ClearBossEvidence();
            return false;
        }
        // A live star can bridge a missing strip briefly. Do not move _seenAt
        // or let time spent attacking count towards a clear screen.
        bool lockedGap = _wipeUntil == 0 && _watchedBoss.HasValue && _battleStart != 0 &&
            _bossFought && _bossLocked && visible && !scene.Transition && !hp.HasValue &&
            !scene.InCombat && frame.CapturedMs - _seenAt is >= 0 and < BossOutcome.TargetGraceMs &&
            FarmView.Prepare(frame) && FarmView.Locked;
        if (lockedGap)
        {
            _sampleAt = frame.CapturedMs;
            _reviewClock = default;
            _reviewUntil = _lockCheckAfter = 0;
            _faceTurns = 0;
        }
        else if (_wipeUntil == 0) ReviewBoss(hp, frame, scene, run, visible, cancel);
        BossInView = hp.HasValue && visible && !scene.Transition;
        if (_defeated.HasValue)
        {
            Defense.Report(run);
            _battleStart = 0;
            ResetApproach();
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
        bool continuing = _battleStart != 0 && visible && _bossFought && !scene.Transition &&
            (panel || hp is { Ratio: > 0 } || hp is { Dots: > 0, Ratio: null } &&
                (_bossContact.BridgePips(frame.CapturedMs, hp, false) ||
                 FarmView.Prepare(frame) && _bossContact.BridgePips(frame.CapturedMs, hp, FarmView.Locked)));
        // The fast scene check misses short bars. Reuse S's trough/gradient test inside
        // ordinary camps only. A boss camp retains its own death and re-lock rules.
        long now = run.NowMs;
        bool ordinary = OrdinaryStation;
        bool otherBoss = ordinary && visible && (scene.InCombat || InStationBattle) && BossBar.Read(frame) != null;
        if (otherBoss || scene.InCombat) FarmView.ForgetSliver();
        if (otherBoss) _lowMobAt = null;
        // Observe the lock even between position and residual-bar samples.
        if (ordinary && _battleStart != 0 && now < _timing.StepUntil && _lastDecision != frame.Sequence)
        {
            if (!visible || otherBoss || !ConfirmFarmLock(frame) || TargetAboveView)
                LostStep(run, visible && !otherBoss && TargetAboveView ? "high" : "lost");
            else CheckStrafe(run);
        }
        bool bar = !otherBoss && (scene.InCombat || continuing || lockedGap);
        bool inspectMob = !bar && visible && ordinary && !otherBoss;
        bool betweenSamples = inspectMob && _pullUntil == 0 && now < _nextBarAt &&
            !(_lowMobAt.HasValue && _lookStep == 2 && now >= _lookAt);
        if (inspectMob && !betweenSamples)
        {
            _nextBarAt = now + 140;
            var observedBar = FarmView.VisibleEnemy(frame, _vision);
            bar = observedBar is { FixedBar: false };
            if (observedBar is { RequiresLock: true } slot && !_slotLogged)
            {
                run.Log.Add("farm.slotVisible", $"x={slot.CenterX:F0} y={slot.CenterY:F0} hp={slot.FillText} star={FarmView.Star}");
                _slotLogged = true;
            }
        }
        // A stationary guard can use the frames between map fixes and bar samples.
        // Party recovery, sightings and leaving the battle still take precedence.
        if (_watchedBoss.HasValue && _plan.Defense != RingAction.Off && _battleStart != 0 && visible && !otherBoss && !scene.Transition && _pullUntil == 0)
        {
            // Accept the next wind-up during the short gap after releasing guard.
            if (now >= _defenseUntil - GuardReleaseGapMs && bar &&
                _lastDecision != frame.Sequence && !_sequence.WatchingHud &&
                CheckDefense(frame, scene, run, cancel)) return true;
            if (now < _defenseUntil)
            {
                if (_lastDecision != frame.Sequence) ObserveBoundary(frame, scene, run, cancel);
                _lastDecision = frame.Sequence;
                return true;
            }
        }
        // The cooperative strike can replace the last sliver of a target bar.
        // Its own icon authorizes only the interaction, never an attack or a kill.
        if (visible && !otherBoss && _plan.AutoBreak && _lastDecision != frame.Sequence &&
            FarmView.BreakVisible(frame, now) && _sequence.TryBreak(now))
        {
            StopStep(run);
            _lastDecision = frame.Sequence;
            if (!ObserveBoundary(frame, scene, run, cancel)) return true;
            cancel.ThrowIfCancellationRequested();
            if (!IsCurrent(frame)) return true;
            run.Release();
            Key(run, scene, "combo", 260);
            return true;
        }
        // A skipped residual-bar check says nothing about the target. Do not cancel a
        // short step or begin the lost-target grace period until a fresh observation.
        if (betweenSamples && _battleStart != 0) return true;
        if (_rescanUntil != 0)
        {
            if (ordinary && visible && !otherBoss && !bar)
                return ContinueRescan(frame, scene, run, cancel);
            ClearRescan();
        }
        int? targetWidth = null;
        if (ordinary && visible && bar && (_pullUntil != 0 || _battleStart == 0))
        {
            bool locked = ConfirmFarmLock(frame);
            var any = FarmView.Enemy();
            var match = locked ? FarmView.Enemy(matchStar: true) : null;
            // The broad scene contour has no full-slot measurement. Never
            // borrow another mob's bar when we can see a different lock.
            targetWidth = FarmGuard.OpeningWidth(locked, any.HasValue, match?.TotalWidth);
            if (_leftDistant && FarmGuard.IgnoreReleasedBar(locked, targetWidth, any?.TotalWidth, now < _probeAfter))
                return Patrolling && ProbeOrdinary(frame, scene, run, cancel);
            if (_pullUntil == 0 && !locked && any is { FixedBar: false } && now < _probeAfter && _battleStart == 0)
                return false;
            if (_pullUntil == 0 && (locked && targetWidth == null || _plan.PullSlot != 0 &&
                (targetWidth is > 0 and < FarmGuard.CloseWidth || !locked && any is { FixedBar: false })))
                BeginPull(run);
        }
        bool opening = _pullUntil != 0;
        if (opening)
        {
            if (!visible && !otherBoss && !scene.Mounted && now < _pullUntil)
            {
                StopStep(run);
                return true;
            }
            if (!otherBoss && visible && Pull(frame, scene, run, targetWidth, cancel)) return true;
            StopStep(run);
            run.Release();
            ResetApproach(keepOrigin: visible && bar && !otherBoss);
            if (!visible || otherBoss) { _battleStart = 0; return false; }
        }
        if (!bar && _reviewUntil > now)
        {
            run.Status("farm.checkBoss");
            _waitUntil = Math.Max(_waitUntil, run.NowMs + 220);
            return true;
        }
        if (!bar)
        {
            if (_battleStart != 0 && ordinary && _sawMobBar && visible && !otherBoss && now - _lastTarget < 5000)
                return ReviewOrdinary(frame, scene, run, cancel);
            if (_battleStart != 0 && _watchedBoss.HasValue && _wipeUntil == 0 &&
                BossOutcome.SearchAgain(now - _lastTarget, _plan.FightLimitMs(true) - (now - _battleStart)))
            {
                if (run.Live.Status != "farm.searchBoss")
                {
                    run.Release();
                    run.Status("farm.searchBoss");
                    run.Log.Add("farm.searchBoss", $"pips={hp?.Dots} fought={_bossFought}");
                }
                if (visible && !scene.Transition && !_sequence.WatchingHud && _lastDecision != frame.Sequence && IsCurrent(frame))
                {
                    _lastDecision = frame.Sequence;
                    if (ObserveBoundary(frame, scene, run, cancel) && BattleLimit == StationLimit.Inside)
                        AcquireInBattle(frame, scene, run, cancel, searching: true);
                }
                return true;
            }
            if (_battleStart != 0 && now - _lastTarget < BossOutcome.TargetGraceMs)
            {
                StopStep(run);
                if (visible && _lastDecision != frame.Sequence)
                {
                    _lastDecision = frame.Sequence;
                    ObserveBoundary(frame, scene, run, cancel);
                }
                return true;
            }
            if (_battleStart != 0)
            {
                run.Release();
                Defense.Report(run);
                if (_watchedBoss.HasValue)
                {
                    run.Log.Add("farm.bossLost",
                        $"gap={now - _lastTarget}ms visible={visible} fought={_bossFought} pips={hp?.Dots} hp={hp?.Ratio:P1} lockSeen={_bossLocked}");
                    BattleError = "farm.bossLost";
                }
                else run.Log.Add("farm.leave");
                _bossContact = default;
                ResetApproach();
                _probeAfter = now;
            }
            _battleStart = 0;
            return Patrolling && visible && ProbeOrdinary(frame, scene, run, cancel);
        }
        if (run.Live.Status == "farm.searchBoss") run.Log.Add("farm.targetFound");
        _lastTarget = now;
        if (ordinary && visible) _sawMobBar = true;
        _absentBars = 0;
        if (!_disengaged)
        {
            Interrupt(run, "farm.fighting");
            if (ordinary) _timing.Released(run.NowMs);
        }
        else if (_watchedBoss.HasValue && run.Live.Status is "farm.checkBoss" or "farmShiny.waitHud" or "farm.searchBoss")
            run.Status("farm.fighting");
        _recovering = true;
        int fightLimit = _plan.FightLimitMs(_watchedBoss.HasValue);
        if (_battleStart == 0 || opening)
        {
            _walkingLock.Reset();
            _leftDistant = false;
            if (_battleStart == 0)
            {
                _farmView?.ResetRing();
                Defense.Begin(_watchedBoss.HasValue ? _plan.Defense : RingAction.Off, run.NowMs);
            }
            run.Log.Add("farm.enter", $"limit={fightLimit / 1000}s defense={_plan.Defense}");
            _lookStep = 0;
            if (!opening) _sequence.Restart();
            if (_battleStart == 0) _battleStart = run.NowMs;
            _checkEntry = ordinary && _plan.AfterPull != 0;
            _logNextHit = ordinary;
            _probeAfter = now;
        }
        if (run.NowMs - _battleStart >= fightLimit)
        {
            run.Release();
            Defense.Report(run);
            BattleError = "farm.timeout";
            return true;
        }
        if (!visible) { StopStep(run); return true; }
        if (_lastDecision == frame.Sequence || !IsCurrent(frame)) return true;
        _lastDecision = frame.Sequence;
        if (!ObserveBoundary(frame, scene, run, cancel)) return true;
        if (AcquireInBattle(frame, scene, run, cancel)) return true;
        if (!FarmView.Prepare(frame) || FarmView.Frame1080 is not { } image) return true;
        var skills = observed ?? SkillIcons.Read(image);
        if (!skills.HudVisible) { _lowMobAt = null; StopStep(run); return true; }
        if (ordinary && _positionFrame == frame.Sequence)
        {
            if (FarmView.Combo) _comboUntil = frame.CapturedMs + BossReviewClock.ComboHoldMs;
            _lowMobAt = !scene.Transition && LowLockedMob(frame) ? now : null;
        }
        var hud = new BattleReading(skills.Q, skills.E, skills.R, skills.Brightness,
            _health.First, _health.Second, _health.Third, _plan.UltSwitch ? PartyHealth.UltMask(frame) : 0,
            PartyHealth.Active(frame), frame.CapturedMs);
        cancel.ThrowIfCancellationRequested();
        if (!IsCurrent(frame)) return true;
        now = run.NowMs;
        if (ordinary && _sequence.FreeToLock(now))
        {
            if (now < _entryUntil) return true;
            if (Reacquire(frame, scene, run, ConfirmFarmLock(frame))) return true;
            if (PrepareAttack(frame, scene, hud, run, now, cancel)) return true;
        }
        cancel.ThrowIfCancellationRequested();
        if (!IsCurrent(frame)) return true;
        if (ordinary && !_timing.CanAttack(frame.CapturedMs, run.NowMs)) return true;
        if (NextOutput(_sequence, _plan, hud, run, run.NowMs) is { } step)
        {
            string key = step.Key;
            Act(run, scene, OutputAction(step), 0);
            if (key is "1" or "2" or "3" or "4")
            {
                _damage.Reset();
                _entryUntil = run.NowMs + 800;
            }
            else if (key is "attack" or "hold" or "E" or "Q" or "R")
            {
                if (ordinary) _timing.Attack(run.NowMs, step);
                _damage.Attack(run.NowMs);
                if (ordinary && (_logNextHit || key != "attack"))
                    run.Log.Add("farm.rotationHit", $"key={key} active={hud.Active} frame={frame.Sequence} age={run.NowMs - frame.CapturedMs}ms");
                _logNextHit = false;
            }
        }
        return true;
    }

    internal InputAction OutputAction(BattleStep step) => step.Key is "attack" or "hold"
        ? Settings.Bindings.CombatPress("attack", step.Duration)
        : new(InputKind.Tap, step.Key switch
        {
            "E" or "Q" or "R" => Settings.Bindings["skill" + step.Key],
            "Shift" => Settings.Bindings["sprint"], "F" => Settings.Bindings["combo"], _ => step.Key
        }, step.Duration);

    internal static BattleStep? NextOutput(BattleSequence sequence, BattlePlan plan, BattleReading hud,
        RunContext run, long now)
    {
        var requested = sequence.PendingSlot;
        var next = sequence.Next(plan, hud, now);
        if (requested is int wanted && sequence.PendingSlot != wanted)
            LogSlot(run, wanted, hud.Active);
        if (next is { Retry: true } retry) run.Log.Add("farm.retryAction", retry.Key);
        if (next is { Key: "1" or "2" or "3" or "4" } change)
        {
            run.Log.Add("farm.rotationSwitch", $"wanted={change.Key} active={hud.Active}");
            run.MarkPulse();
        }
        return next;
    }

    internal bool ConfirmFarmLock(Frame frame)
    {
        if (!FarmView.ConfirmLock(frame, _vision)) return false;
        if (OrdinaryStation || ReturningFromMob) _mobLockAt = frame.CapturedMs;
        return true;
    }
    internal bool CanChase(Frame frame, bool combo) => FarmView.CanChase(frame, _vision, combo);
    internal Target? VisibleEnemy(Frame frame, BossReading? boss) => FarmView.VisibleEnemy(frame, _vision, boss);

    private static void LogSlot(RunContext run, int wanted, int active) =>
        run.Log.Add(active == 0 ? "farm.slotUnknown" : active == wanted ? "farm.slotConfirmed" : "farm.slotMiss",
            $"wanted={wanted} active={active}");

    private bool Reacquire(Frame frame, Scene scene, RunContext run, bool locked)
    {
        if (!locked) LostStep(run);
        if (locked && !_relock.Awaiting)
        {
            _relock.Reset();
            return false;
        }
        var bar = locked ? null : FarmView.Enemy();
        int turn = bar is { FixedBar: false } target ? FarmGuard.CentreTurn(target.CenterX, Calibration.PixelsPerDegree) : 0;
        if (!IsCurrent(frame)) return true;
        if (locked && _relock.Awaiting) run.Log.Add("farm.lockRestored");
        var correction = _relock.Observe(frame.CapturedMs, run.NowMs, locked, bar is { FixedBar: false }, turn != 0);
        switch (correction)
        {
            case LockCorrection.Turn:
                Act(run, scene, new(InputKind.Turn, Value: turn), 100);
                return true;
            case LockCorrection.Press:
                Act(run, scene, new(InputKind.Press, "middle", 55), 115);
                run.Log.Add("farm.reacquire", $"x={bar?.CenterX:F0}");
                return true;
            case LockCorrection.Miss:
                run.Log.Add("farm.lockMiss");
                return false;
            default:
                return correction == LockCorrection.Wait;
        }
    }
}
