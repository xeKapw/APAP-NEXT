using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia.Farm;

public sealed partial class FarmEngine
{
    private enum Stage { Round, Scan, Confirm, Centre, SecondCentre, Lock, Loop, Search, Depart }
    private readonly LockSearch _search = new();
    private readonly BattlePlan? _outputPlan;
    private BattleSequence? _output;

    private Stage _fight;
    private WorldPoint _origin;
    private bool _inCombat;
    private Target? _idleReference;
    private bool _startedInCombo, _everSawCombo, _confirmed;
    private bool _rotate;
    private long? _lowMobAt;
    private int _round, _clearedRounds, _failedEngages, _hpFrames, _scanStep, _lockedStreak, _confirmTries;
    private int _absentTicks, _leashStreak;
    private bool _unlockedOnce, _hasScanYaw;
    private double _turned, _scanYaw;
    private const int DecisionMs = 115;
    private long _spotStartedAt, _fightStartedAt, _phaseAt, _loopAt;
    private long? _absentSince;
    private SkillReadiness _skills;
    private long _gapCloseAt, _skillCastAt, _lastRAt, _lastEAt, _checkStarAt;
    private long _defenseUntil;
    private readonly PartyChange _opener = new();
    private bool _retryOpener;
    private double SpotSeconds => Mixed && _route.Points[_index].Station is { Seconds: > 0 } area
        ? Math.Min(area.Seconds, _settings.SpotTotalTimeoutS) : _settings.SpotTotalTimeoutS;

    private void StartFight(RunContext run, long now, long? landingAt = null)
    {
        var point = _route.Points[_index];
        if (_landNext != Next.FightHere || !_route.CombatStop(point)) throw new DataError("farm.badZone");
        _keys.Stop(run);
        // Each S search on a mixed sweep has its own leash. StationBoundary
        // still checks the authored centre, soft limit and hard exclusions.
        var search = Mixed ? point.Station!.SearchStep() : "rotate";
        _rotate = search == "rotate";
        (_mode, _origin) = (Mode.Fight, _located && search == "sweep" ? _here : point.Position);
        (_round, _clearedRounds, _failedEngages) = (0, 0, 0);
        _lowMobAt = null;
        (_spotStartedAt, _fight) = (now, Stage.Search);
        _search.Start(opening: true, landingAt: landingAt);
        _reviewStartedAt = now;
        _combatGap.Restart();
        _skillCastAt = _lastRAt = _lastEAt = long.MinValue / 2;
        int active = _picture is { } frame ? PartyHealth.Active(frame) : 0;
        int wanted = _party[0][0] - '0';
        _opener.Cancel();
        _retryOpener = false;
        if (active != wanted)
        {
            run.Send(Slot(0));
            if (landingAt.HasValue) _opener.Request(now, active, wanted);
        }
        _script.Wait(130);
        run.Status("farmShiny.opening");
    }

    private FarmStep Fight(RunContext run, long now, CancellationToken cancel)
    {
        if (_opener.Pending && _picture is { } frame && _game.IsCurrent(frame))
        {
            int active = PartyHealth.Active(frame);
            var result = _opener.Observe(frame.CapturedMs, active);
            if (result != ChangeResult.Wait) _opener.Log(run, active, result);
            if (result == ChangeResult.Confirmed) run.MarkPulse();
        }
        if (_script.Tick(now, run)) return FarmStep.Running;
        return _fight switch
        {
            Stage.Round => NewRound(run, now),
            Stage.Scan => Scan(run, now),
            Stage.Confirm => Confirm(run, now),
            Stage.Centre or Stage.SecondCentre => AfterCentre(),
            Stage.Lock => Lock(run, now),
            Stage.Search => CheckLock(run, now),
            Stage.Depart => SpotDone(run, now),
            _ => CombatLoop(run, now, cancel),
        };
    }

    private FarmStep CheckLock(RunContext run, long now)
    {
        bool exhausted = _round >= _settings.MaxTargetsPerSpot ||
            now - _spotStartedAt >= (long)(SpotSeconds * 1000);
        bool star = _vision.Locked;
        if (!star && (exhausted || _search.Due(now) || now >= _checkStarAt) && _picture is { } picture)
        {
            _checkStarAt = now + 150;
            star = _game.ConfirmFarmLock(picture);
        }
        bool target = !exhausted && (star || _search.SawStar) && (_bar != null ||
            star && (_bossBar is { Ratio: > 0 } || _bossPanel) ||
            Plates().Length > 0);
        bool first = star && !_search.SawStar;
        var action = _search.Observe(now, star, target, exhausted);
        // A new target, a lingering fight or a search budget expiry cannot start
        // a shared cooldown. Preserve S's own result and residual search rules.
        if (_combo || _inCombat || _bar != null || star || exhausted)
        {
            _lowMobAt = null;
            _bossEvidence.BreakObservation();
        }
        else if (_bossEvidence.Pending && _picture is { } check)
            _bossEvidence.Missing(check.CapturedMs, _inCombat, star, _combo);
        if (first && !exhausted) run.Log.Add("farmShiny.residualLocked");
        switch (action)
        {
            case LockAction.Wait when !_retryOpener && _search.CanCheckOpener(now) &&
                _picture is { } idle && _opener.RetryDue(idle.CapturedMs):
                _retryOpener = true;
                if (_combo || _inCombat || _bar != null || _bossBar != null) break;
                int wanted = _opener.Wanted;
                int active = PartyHealth.Active(idle);
                if (active != _opener.From) break;
                var hp = PartyHealth.Read(idle);
                double health = wanted switch { 1 => hp.First, 2 => hp.Second, _ => hp.Third };
                if (health > .03 && _game.IsCurrent(idle))
                {
                    run.Send(Slot(0));
                    _opener.Request(now, active, wanted);
                    run.Log.Add("farm.retryAction", _party[0]);
                }
                break;
            case LockAction.Probe:
                run.Send(new(InputKind.Press, "middle", 55));
                run.Log.Add("farmShiny.residualProbe", _search.Attempts.ToString());
                break;
            case LockAction.Engage:
                _round++;
                _startedInCombo = _combo;
                run.Status("farmShiny.fight");
                return BeginLoop(run, now);
            case LockAction.UnlockThenScan:
                run.Send(new(InputKind.Press, "middle", 55));
                run.Log.Add("farmShiny.openingUnlock");
                _script.Wait(150);
                goto case LockAction.Scan;
            case LockAction.Scan:
                run.Status(_rotate ? "farmShiny.openingScan" : "farmShiny.checkFront");
                _fight = Stage.Round;
                break;
            case LockAction.Unlock:
                run.Send(new(InputKind.Press, "middle", 55));
                run.Log.Add("farmShiny.residualUnlock");
                // Let the press finish before SpotDone releases inputs or takes off.
                _script.Wait(100);
                _fight = Stage.Depart;
                break;
            case LockAction.Leave:
                if (_bossEvidence.WaitForClear && !_search.SawStar && _search.Attempts == 3)
                    return FarmStep.Running;
                if (_picture is { } end && _clearedRounds > 0 &&
                    _bossEvidence.Confirmed(end.CapturedMs, _search.Attempts, _search.SawStar) && _game.ClearView(end))
                {
                    BossFinish = (_bossHit, _here);
                    if (_bossEvidence.Burst) run.Log.Add("farm.bossBurst", $"S point={_index + 1} probes={_search.Attempts}");
                }
                if (_lowMobAt is long cleared && !_search.SawStar && _search.Attempts == 3 &&
                    _picture is { } last && BossBar.Read(last) == null)
                    _game.ConfirmMobClear(last, cleared);
                run.Log.Add("farmShiny.residualLeave");
                return SpotDone(run, now);
        }
        return FarmStep.Running;
    }

    /// <summary>Initial acquisition and retries before the first confirmed kill.</summary>
    private FarmStep NewRound(RunContext run, long now)
    {
        if (_round >= _settings.MaxTargetsPerSpot || now - _spotStartedAt >= (long)(SpotSeconds * 1000))
            return SpotDone(run, now);
        _round++;
        _startedInCombo = false;
        (_scanStep, _turned, _hasScanYaw, _unlockedOnce, _lockedStreak) = (0, 0, false, false, 0);
        _fight = Stage.Scan;
        return FarmStep.Running;
    }

    /// <summary>Twelve steps of 60 degrees. The camera turns until a target shows or a full circle is covered.</summary>
    private FarmStep Scan(RunContext run, long now)
    {
        if (_combo && _bar != null) return EngageOrLoop(run, now, _bar, true);
        if (_yaw is { } yaw)
        {
            if (_hasScanYaw)
            {
                double delta = Geometry.Turn(_scanYaw, yaw);
                if (delta > 0 && delta <= 135) _turned += delta;
                // A camera that did not follow two turns in a row is locked: one middle click frees it.
                _lockedStreak = !_unlockedOnce && Math.Abs(delta) < 5 ? _lockedStreak + 1 : 0;
                if (_lockedStreak >= 2 && _vision.Locked)
                {
                    (_lockedStreak, _unlockedOnce) = (0, true);
                    run.Send(new(InputKind.Press, "middle", 55));
                    _script.Wait(90);
                }
            }
            (_scanYaw, _hasScanYaw) = (yaw, true);
        }
        if (_script.Busy) return FarmStep.Running;
        Target[] plates = Plates();
        var idle = plates.Length > 0 ? plates[0] : (Target?)null;
        // A large, clear nameplate is engaged at once. Anything weaker is re-checked on a later frame.
        if (idle is { Score: >= 0.72, Scale: >= 0.68 }) return EngageOrLoop(run, now, idle, false);
        if (_bar is not null || idle is not null)
        {
            (_idleReference, _confirmTries, _phaseAt, _fight) = (idle, 0, now + 65, Stage.Confirm);
            return FarmStep.Running;
        }
        return TurnOrFinish(run, now);
    }

    private FarmStep Confirm(RunContext run, long now)
    {
        if (now < _phaseAt) return FarmStep.Running;
        Target[] plates = Plates();
        var again = _bar is { } bar ? bar : plates.Length > 0 ? plates[0] : (Target?)null;
        // The second hit counts when the combo counter shows, or when it lies near the first one.
        bool near = again is { } second && (_idleReference is not { } first ||
            Math.Abs(second.CenterX - first.CenterX) <= 380 && Math.Abs(second.CenterY - first.CenterY) <= 210);
        if (_combo && again != null) return EngageOrLoop(run, now, again, true);
        if (near && again is not null) return EngageOrLoop(run, now, again, false);
        if (++_confirmTries < 2)
        {
            _phaseAt = now + 65;
            return FarmStep.Running;
        }
        _fight = Stage.Scan;
        return TurnOrFinish(run, now);
    }

    /// <summary>Turns to the next step, or ends the scan once a full circle or all twelve steps are used up.</summary>
    private FarmStep TurnOrFinish(RunContext run, long now)
    {
        // Six turns cover a full circle. The twelfth step is the last either way.
        if (!_rotate || _scanStep >= 5 && _turned >= 360 || _scanStep >= 11) return SpotDone(run, now);
        _scanStep++;
        // 60 degrees, sent as six smaller moves so the camera keeps up.
        _game.QueueSearchTurn(_script);
        return FarmStep.Running;
    }

    private FarmStep EngageOrLoop(RunContext run, long now, Target? target, bool inCombo)
    {
        _startedInCombo = inCombo;
        // Every nameplate scale is at or above the closeness threshold, so a target never has to be walked up to.
        if (inCombo || target is null) return BeginLoop(run, now);
        return Centre(target.Value.CenterX, Stage.Centre);
    }

    /// <summary>Turns the camera towards a screen column. Corrections under 14 px are skipped.</summary>
    private FarmStep Centre(double columnX, Stage next)
    {
        _fight = next;
        int dx = FarmGuard.CentreTurn(columnX, _calibration.PixelsPerDegree);
        if (dx == 0) return FarmStep.Running;
        for (int i = 0; i < 4; i++) _script.Add(new(InputKind.Turn, Value: dx / 4 + (i == 3 ? dx - dx / 4 * 4 : 0)), 7);
        _script.Wait(40);
        return FarmStep.Running;
    }

    private FarmStep AfterCentre()
    {
        // A second correction needs a new observation, not the offset before the first turn.
        if (_fight == Stage.Centre && (_bar ?? Plates().FirstOrDefault()) is { CenterX: > 0 } current &&
            Math.Abs(current.CenterX - 960) > 95) return Centre(current.CenterX, Stage.SecondCentre);
        _fight = Stage.Lock;
        return FarmStep.Running;
    }

    private FarmStep Lock(RunContext run, long now)
    {
        if (_combo && _bar != null) return EngageOrLoop(run, now, _bar, true);
        if (_picture is { } picture && _game.ConfirmFarmLock(picture)) return BeginLoop(run, now);
        run.Send(new(InputKind.Press, "middle", 55));
        _script.Wait(75);
        return BeginLoop(run, now + 75);
    }

    private FarmStep BeginLoop(RunContext run, long now)
    {
        _defenseUntil = 0;
        _vision.ResetRing();
        _game.Defense.Begin(_bossPoint ? _outputPlan?.Defense ?? RingAction.Off : RingAction.Off, run.NowMs);
        if (_bossPoint) run.Log.Add("farm.ringMode", $"S defense={_outputPlan?.Defense ?? RingAction.Off}");
        if (_outputPlan != null) (_output ??= new()).Restart();
        _vision.ForgetSliver();
        _bossEvidence.BreakObservation();
        // The acquisition frame can be the only locked boss frame before a one-hit kill.
        if (_bossPoint && _bossBar.HasValue && _picture is { } opening)
            ObserveBoss(opening, _bossBar);
        _fight = Stage.Loop;
        (_fightStartedAt, _loopAt) = (now, 0);
        _everSawCombo = _confirmed = _startedInCombo || _bossEvidence.Burst;
        _lowMobAt = null;
        _hpFrames = _absentTicks = _leashStreak = 0;
        _absentSince = null;
        _gapCloseAt = now;
        if (Mixed) _game.CombatGround.Reset(_route.Points[_index].Height);
        return FarmStep.Running;
    }

    private bool CheckDefense(Frame frame, Scene scene, RunContext run, CancellationToken cancel)
    {
        if (run.NowMs < _defenseUntil - GameSession.GuardReleaseGapMs) return true;
        var color = _game.Defense.Read(_vision, frame, run);
        if (color == RingColor.None) return run.NowMs < _defenseUntil;
        string? side = null;
        string reason = "";
        if (color != RingColor.Gold)
        {
            if (!_located) reason = "position";
            else if (_yaw is not { } yaw) reason = "heading";
            else
            {
                var area = new CombatArea(_route.Points[_index], _route.Fences, _origin, _settings.MaxLeashM);
                side = _game.CombatGround.DodgeSide(area, _here, yaw, _vision.Star?.X, out reason);
            }
        }
        cancel.ThrowIfCancellationRequested();
        _defenseUntil = _game.Defend(frame, scene, run, side, color, reason);
        if (_defenseUntil == 0) return false;
        _keys.Forget();
        _combatTiming.Released(run.NowMs);
        return true;
    }

    /// <summary>The fight itself, one decision per 115 ms: a skill when one is ready, attacks in between.</summary>
    private FarmStep CombatLoop(RunContext run, long now, CancellationToken cancel)
    {
        if (now - _loopAt < DecisionMs) return FarmStep.Running;
        _loopAt = now;
        // A finishing ultimate can leave only a brief combo label. It still
        // confirms combat, even while a missing bar cannot establish a kill.
        if (_combo) (_everSawCombo, _confirmed) = (true, true);
        // The whole spot has a time budget. A target that never fought back has a shorter one.
        bool budget = now - _spotStartedAt >= (long)(_settings.EngagementLimitS * 1000);
        if (budget || !_everSawCombo && now - _fightStartedAt >= (long)(_settings.SingleTargetTimeoutS * 1000))
        {
            run.Log.Add("farmShiny.combatTimeout", $"spot={now - _spotStartedAt}ms target={now - _fightStartedAt}ms");
            return LeaveFight(run, FightExit.TimedOut);
        }
        if (_picture is not { } live) return FarmStep.Running;
        bool recentR = now - _lastRAt <= 4500;
        // A fixed bar never supplies a movement target. In an explicit boss area
        // it can confirm a visible lock even without a floating health bar.
        bool lockedBoss = _bar == null && !_bossPoint && _confirmed && _vision.Locked &&
            _picture is { } current && BossBar.Read(current) is { Dots: > 0, Ratio: > 0 };
        if (_bossPoint && _picture is { } observation && (_bossBar != null || !recentR))
            lockedBoss = ObserveBoss(observation, _bossBar) && _bar == null;
        if (!_combatTiming.CanAttack(live.CapturedMs, now)) return FarmStep.Running;
        // The minimap can return before the target bar and combo counter. Absence during
        // this window is not evidence of a kill, even when positioning already works.
        if (recentR && _bar is null && !lockedBoss)
        {
            _vision.ForgetSliver();
            _lowMobAt = null;
            (_absentTicks, _absentSince, _leashStreak) = (0, null, 0);
            return FarmStep.Running;
        }
        // Three frames outside the leash without fighting: the target is given up.
        bool outside = !recentR && !_combo && _located && _here.DistanceTo(_origin) > _settings.MaxLeashM;
        _leashStreak = outside ? _leashStreak + 1 : 0;
        if (_leashStreak >= 3)
        {
            run.Status("farmShiny.leashed");
            run.Log.Add("farmShiny.leashed", _here.DistanceTo(_origin).ToString("F1"));
            return LeaveFight(run, FightExit.Leashed);
        }
        if (_bossPoint || outside || lockedBoss || recentR || _inCombat) _vision.ForgetSliver();
        if (!_bossPoint && (_bar != null || lockedBoss))
        {
            bool low = !lockedBoss && !outside && _picture is { } picture && _game.LowLockedMob(picture) &&
                BossBar.Read(picture) == null;
            if (!low) _vision.ForgetSliver();
            _lowMobAt = Mixed && low ? now : null;
        }
        else if (_lowMobAt.HasValue && _vision.Star is { } star && FarmGuard.StarRadiusSquared(star.X, star.Y) > 1)
            _lowMobAt = null;
        _hpFrames = _bar is null && !lockedBoss ? 0 : _hpFrames + 1;
        if (_hpFrames >= 3) _confirmed = true;
        if (_confirmed)
        {
            if (_bar == null && !lockedBoss)
            {
                _absentSince ??= now;
                _absentTicks++;
            }
            var state = FarmGuard.Target(_bar != null || lockedBoss, _combo || _inCombat, _absentTicks, now - (_absentSince ?? now));
            // A surviving star can be a transferred lock. Recheck it once
            // before counting the round, without extending S's time budget.
            if (state == TargetState.Clear && !_bossPoint && _picture is { } last &&
                _game.ConfirmFarmLock(last)) state = TargetState.Rescan;
            switch (state)
            {
                case TargetState.Rescan:
                    if (_bossEvidence.Burst || _bossEvidence.Pending && _combo && !_inCombat)
                        return FarmStep.Running;
                    run.Log.Add("farmShiny.disengaged");
                    run.Status("farmShiny.disengaged");
                    return LeaveFight(run, FightExit.LostTarget);
                case TargetState.Clear:
                    run.Status("farmShiny.roundDone");
                    return LeaveFight(run, _everSawCombo ? FightExit.Cleared : FightExit.NoTarget);
                case TargetState.Wait:
                    if (!_bossPoint && !outside && !_inCombat && now - _skillCastAt >= 650 &&
                        _picture is { } sample && _game.FinishSliver(sample))
                    {
                        _lowMobAt = null;
                        if (!_game.IsCurrent(sample)) return FarmStep.Running;
                        run.Log.Add("farm.sliverProbe", $"frame={sample.Sequence} star={_vision.Star}");
                        SendHit(run, "attack");
                    }
                    return FarmStep.Running;
            }
            _absentTicks = 0;
            _absentSince = null;
            if (!_everSawCombo && now - _fightStartedAt >= 3000)
            {
                run.Status("farmShiny.noHit");
                return LeaveFight(run, FightExit.NoTarget);
            }
            if (!lockedBoss && _bar is { FixedBar: false } target &&
                CloseGap(run, now, target, cancel) is { } movement) return movement;
            if (_outputPlan != null && _output != null)
            {
                if (_picture is not { } frame || !_game.IsCurrent(frame)) return FarmStep.Running;
                var hp = PartyHealth.Read(frame);
                var hud = new BattleReading(_skills.Q, _skills.E, _skills.R, _skills.Brightness,
                    hp.First, hp.Second, hp.Third, _outputPlan.UltSwitch ? PartyHealth.UltMask(frame) : 0,
                    PartyHealth.Active(frame), frame.CapturedMs);
                if (GameSession.NextOutput(_output, _outputPlan, hud, run, now) is { } step)
                {
                    run.Send(_game.OutputAction(step));
                    _combatTiming.Attack(run.NowMs, step);
                    if (step.Key is "Q" or "E" or "R") _skillCastAt = now;
                    if (step.Key == "R") _lastRAt = now;
                    if (step.Key == "E") _lastEAt = now;
                }
                return FarmStep.Running;
            }
            bool skillFree = now - _skillCastAt >= 650;
            if (skillFree && now - _lastEAt >= BattleSequence.EToRMs && FarmGuard.Cast(_skills.R, now - _lastRAt, 8000))
            {
                run.Log.Add("farmShiny.requestR");
                SendHit(run, "R");
                (_skillCastAt, _lastRAt) = (now, now);
            }
            else if (skillFree && FarmGuard.Cast(_skills.E, now - _lastEAt, 4500))
            {
                SendHit(run, "E");
                (_skillCastAt, _lastEAt) = (now, now);
            }
            else SendHit(run, "attack");
        }
        else
        {
            // Nothing confirmed the fight yet: keep attacking, but not for more than five seconds.
            if (now - _fightStartedAt >= 5000)
            {
                if (_clearedRounds == 0 && _vision.Locked)
                    run.Send(new(InputKind.Press, "middle", 55));
                return LeaveFight(run, FightExit.NoTarget);
            }
            if (now - _skillCastAt >= 650 && FarmGuard.Cast(_skills.E, now - _lastEAt, 4500))
            {
                SendHit(run, "E");
                (_skillCastAt, _lastEAt) = (now, now);
            }
            else SendHit(run, "attack");
        }
        return FarmStep.Running;
    }

    private void SendHit(RunContext run, string key)
    {
        var hit = new BattleStep(key, key == "attack" ? 45 : 55);
        run.Send(_game.OutputAction(hit));
        if (key == "E") _output?.ProtectE(run.NowMs);
        _combatTiming.Attack(run.NowMs, hit);
    }

    private FarmStep LeaveFight(RunContext run, FightExit exit)
    {
        _game.Defense.Report(run);
        _vision.ForgetSliver();
        run.Release();
        _keys.Forget();
        if (exit == FightExit.Cleared) _clearedRounds++;
        else
        {
            _bossEvidence.BreakObservation();
            _lowMobAt = null;
        }
        if (exit == FightExit.NoTarget) _failedEngages++;
        switch (FarmGuard.AfterFight(exit, _clearedRounds, _failedEngages))
        {
            case FollowUp.Residual:
                _search.Start();
                _fight = Stage.Search;
                _script.Wait(170);
                run.Status("farmShiny.residual");
                return FarmStep.Running;
            case FollowUp.Retry:
                _script.Wait(100);
                _fight = Stage.Round;
                return FarmStep.Running;
            default:
                return SpotDone(run, run.NowMs, exit);
        }
    }

    private FarmStep SpotDone(RunContext run, long now, FightExit? exit = null)
    {
        if (_bossPoint && BossFinish == null && (_bossEngaged || exit == FightExit.TimedOut))
        {
            run.Log.Add(exit == FightExit.TimedOut ? "farm.timeout" : "farm.bossLost",
                $"line={_route.Id} point={_index + 1} id={_route.Points[_index].PointId} exit={exit} engaged={_bossEngaged} pending={_bossEvidence.Pending} dots={_bossBar?.Dots} hp={_bossBar?.Ratio:F3}");
            return EndStation(run, FarmStep.Failed);
        }
        if (_clearedRounds > 0)
        {
            SpotsCleared++;
            run.Log.Add("farmShiny.spotCleared", _clearedRounds.ToString());
            SpotCleared?.Invoke(_route.Points[_index].Position);
        }
        else
        {
            SpotsSkipped++;
            if (exit == null) run.Log.Add("farmShiny.spotEmpty");
            else if (exit == FightExit.NoTarget) run.Log.Add("farmShiny.noHit");
        }
        if (Mixed) return EndStation(run);
        ResetSteering();
        // The next point is flown to: on the ground, the travel mounts again by itself.
        _mode = Mode.Travel;
        return Advance(run, now);
    }
}
