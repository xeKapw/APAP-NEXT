using Apap.Core;
using Apap.Games.AzurPromilia.Farm;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

public sealed partial class GameSession
{
    internal CombatGround CombatGround { get; set; } = new(null, null);
    private WorldPoint[][]? _battleFences;
    private WorldPoint? _firstFix;
    private long? _dodgeFixAt;
    private WorldPoint _dodgeFix;
    private long _boundaryAfter, _positionFrame = -1;
    public StationLimit BattleLimit { get; private set; }

    private long _pullUntil, _pullAt, _entryUntil, _strafeAfter, _meleeProbeAt;
    private CombatTiming _timing;
    private long? _pullLostAt;
    private readonly BarRelock _relock = new();
    private long _switchAt;
    private int _shots, _switchTries;
    private double? _beforeShot;
    private bool _logNextHit, _slotLogged;
    private bool _checkEntry;
    private bool _edge, _leftDistant, _jumped, _stopChase;
    private string? _stepKey;
    private readonly DamageFeedback _damage = new();
    private double? _lastHeading;
    private double _spin;
    private long _lastSpinAt;
    internal const int GuardReleaseGapMs = 60;
    private long _defenseUntil;
    internal readonly RingDiagnostics Defense = new();
    private bool TargetAboveView => FarmView.Star is { } star && FarmGuard.AboveView(star.X, star.Y);

    internal long Defend(Frame frame, Scene scene, RunContext run, string? side, RingColor color, string reason)
    {
        long age = run.NowMs - frame.CapturedMs;
        if (age > 220 || !IsCurrent(frame))
        {
            Defense.Skip(run, frame, color, age > 220 ? "late" : "capture");
            return 0;
        }
        bool guard = color == RingColor.Gold;
        var input = guard ? Settings.Bindings.CombatPress("counter", 420)
            : new InputAction(InputKind.Tap, Settings.Bindings["sprint"], 80);
        // Cancel the old attack hold or movement before taking over the pointer.
        run.Release();
        if (side != null) run.Send(new(InputKind.Hold, Settings.Bindings[side], 150));
        Act(run, scene, input, 0);
        long until = run.NowMs + (guard ? input.DurationMs + GuardReleaseGapMs : 220);
        Defense.Sent(run, frame, color, age, guard ? input.Key :
            (side == null ? "" : Settings.Bindings[side] + "+") + Settings.Bindings["sprint"], reason);
        return until;
    }

    private bool CheckDefense(Frame frame, Scene scene, RunContext run, CancellationToken cancel)
    {
        var color = Defense.Read(FarmView, frame, run);
        if (color == RingColor.None) return false;
        string? side = null;
        string reason = "";
        if (color != RingColor.Gold)
        {
            // A direction is optional. Never wait for a new map fix during a cue.
            if (_dodgeFixAt is not long at || frame.CapturedMs - at is < 0 or > 300) reason = "position";
            else if ((scene.CameraDeg ?? scene.HeadingDeg) is not { } yaw) reason = "heading";
            else if (_firstFix is not { } origin) reason = "origin";
            else side = CombatGround.DodgeSide(new(_station!, _battleFences, origin, 20), _dodgeFix, yaw, FarmView.Star?.X, out reason);
        }
        cancel.ThrowIfCancellationRequested();
        StopStep(run);
        _defenseUntil = Defend(frame, scene, run, side, color, reason);
        if (_defenseUntil == 0) return false;
        _lastDecision = frame.Sequence;
        _damage.Reset();
        return true;
    }

    private void ResetApproach(bool keepOrigin = false)
    {
        ClearRescan();
        _boundaryAfter = _pullUntil = _pullAt = _entryUntil = _strafeAfter = 0;
        _positionFrame = -1;
        _dodgeFixAt = null;
        BattleLimit = StationLimit.Inside;
        if (!keepOrigin)
        {
            _firstFix = null;
            _timing = default;
        }
        _shots = _switchTries = 0;
        _beforeShot = null;
        _logNextHit = _slotLogged = false;
        _checkEntry = false;
        _switchAt = 0;
        _relock.Reset();
        _pullLostAt = null;
        _edge = _leftDistant = _jumped = _stopChase = false;
        _stepKey = null;
        _defenseUntil = 0;
        _lastHeading = null;
        _spin = 0;
        _damage.Reset();
        _farmView?.ResetRing();
    }

    private bool ObserveBoundary(Frame frame, Scene scene, RunContext run, CancellationToken cancel)
    {
        var point = _station!;
        long now = run.NowMs;
        if (now < _boundaryAfter) return true;
        _boundaryAfter = now + 140;
        if (MeasureFence(frame, scene, point.Position, run, cancel) == null || run.Live.Pose is not { } here)
        {
            StopStep(run);
            return IsCurrent(frame);
        }
        _positionFrame = frame.Sequence;
        _dodgeFix = here;
        _dodgeFixAt = frame.CapturedMs;
        if (_firstFix == null) CombatGround.Reset(point.Height);
        _firstFix ??= here;
        CombatGround.Observe(here, frame.CapturedMs);
        BattleLimit = point.Station!.Limit(point.Position, here, _battleFences);
        if (BattleLimit == StationLimit.Inside) return true;
        run.Release();
        // Ordinary returns check the lock on fresh frames, even when navigation
        // (rather than a combat step) was what crossed the boundary.
        if (BattleLimit == StationLimit.Soft && !OrdinaryStation && ConfirmFarmLock(frame) && IsCurrent(frame))
            Act(run, scene, new(InputKind.Press, "middle", 55), 0);
        return false;
    }

    private bool ClearStep(Scene scene, RunContext run, double meters)
    {
        if (_positionFrame != scene.FrameId || run.Live.Pose is not { } here ||
            (scene.CameraDeg ?? scene.HeadingDeg) is not { } yaw || _firstFix is not { } origin) return false;
        var target = Geometry.Offset(here, yaw, meters);
        return new CombatArea(_station!, _battleFences, origin, 20).Allows(here, target);
    }

    private void StopStep(RunContext run, string? reason = null)
    {
        if (_stepKey != null && run.NowMs < _timing.StepUntil)
        {
            run.Send(new(InputKind.Release, _stepKey));
            _timing.Released(run.NowMs);
            if (reason != null) run.Log.Add("farm.holdPosition", $"key={_stepKey} reason={reason}");
        }
        _stepKey = null;
    }

    private void LostStep(RunContext run, string reason = "lost")
    {
        StopStep(run, reason);
        _damage.Reset();
    }

    private bool StepToward(Frame frame, Scene scene, RunContext run, CancellationToken cancel, int ms, int side = 0)
    {
        if (_positionFrame != frame.Sequence || run.Live.Pose is not { } here ||
            (scene.CameraDeg ?? scene.HeadingDeg) is not { } yaw || _firstFix is not { } origin) return false;
        var area = new CombatArea(_station!, _battleFences, origin, 20);
        var planned = CombatGround.Plan(area, here, yaw, new(side, ms), cancel);
        cancel.ThrowIfCancellationRequested();
        if (!IsCurrent(frame)) return true;
        if (planned is not { } move)
        {
            if (side == 0 && _pullUntil == 0)
            {
                // Count separate misses, never repeated frames from one blocked correction.
                _damage.Reset();
                CombatGround.Blocked();
            }
            return false;
        }
        if (!_timing.CanMove(run.NowMs))
        {
            _boundaryAfter = 0;
            return true;
        }
        (side, ms) = (move.Side, move.Ms);
        _stepKey = Settings.Bindings[move.Binding];
        _lastHeading = scene.HeadingDeg;
        Act(run, scene, new(InputKind.Hold, _stepKey, ms), 0);
        // A detour must survive an already centred bar.
        _timing.Step(run.NowMs + ms, move.Detour ? 0 : side);
        CombatGround.Sent(here, yaw, move, _timing.StepUntil);
        if (move.Detour) _damage.Reset();
        _boundaryAfter = Math.Min(_boundaryAfter, _timing.StepUntil);
        var bar = FarmView.Enemy(matchStar: true);
        if (_pullUntil == 0) _logNextHit = true;
        run.Log.Add("farm.combatStep", $"pull={_pullUntil != 0} key={_stepKey} ms={ms} detour={move.Detour} star={FarmView.Star} barX={bar?.CenterX:F0}");
        if (side != 0) _strafeAfter = _pullUntil != 0 ? _pullUntil : _timing.StepUntil + 1150;
        else if (_pullUntil == 0)
        {
            run.Log.Add("farm.whiff", $"{bar?.Width}/{bar?.TotalWidth}");
            _damage.Reset();
        }
        return true;
    }

    private bool CentreEnemy(Frame frame, Scene scene, RunContext run, bool approaching, CancellationToken cancel)
    {
        if (run.NowMs < _strafeAfter || FarmView.Star is not { } star) return false;
        int pulse = FarmGuard.Strafe(star.X, star.Y, FarmView.Enemy(matchStar: true), approaching);
        return pulse != 0 && StepToward(frame, scene, run, cancel, Math.Abs(pulse), Math.Sign(pulse));
    }

    private void CheckStrafe(RunContext run)
    {
        if (!_timing.Strafed || run.NowMs >= _timing.StepUntil || FarmView.Star is not { } star) return;
        double x = FarmView.Enemy(matchStar: true)?.CenterX ?? star.X;
        if (_timing.ReachedCentre(x)) StopStep(run, "centred");
    }

    private void BeginPull(RunContext run)
    {
        _walkingLock.Reset();
        // The previous target may still own a charged attack. Interrupt releases
        // movement on the first encounter only, not on an automatic lock transfer.
        if (_disengaged) run.Release();
        ResetApproach(keepOrigin: _battleStart != 0);
        if (_firstFix != null) CombatGround.Reset(_station?.Height);
        _sequence.Restart();
        Interrupt(run, "farm.fighting");
        _timing.Released(run.NowMs);
        _recovering = true;
        _meleeProbeAt = run.NowMs + FarmGuard.ProbeIntervalMs;
        _pullUntil = run.NowMs + (_plan!.PullSlot == 0 ? FarmGuard.MeleeWindowMs : 6000);
    }

    private bool LeavePull(Scene scene, RunContext run, bool locked, bool distant = false)
    {
        string detail = $"slot={_plan!.PullSlot} shots={_shots} locked={locked} remaining={_pullUntil - run.NowMs}ms";
        run.Release();
        ResetApproach();
        _battleStart = 0;
        _leftDistant = distant;
        _probeAfter = _releaseUntil = run.NowMs + (distant ? 3000 : 4000);
        run.Log.Add(distant ? "farm.edgeSkip" : "farm.pullMiss", detail);
        if (locked) UnlockForWalk(scene, run, "pull");
        else _walkingLock.Begin(run.NowMs);
        return true;
    }

    private void BasicHit(Scene scene, RunContext run)
    {
        var hit = new BattleStep("attack", 45);
        Act(run, scene, OutputAction(hit), 0);
        _timing.Attack(run.NowMs, hit);
    }

    private void OpeningHit(Scene scene, RunContext run, int observeMs)
    {
        var bar = FarmView.Enemy(matchStar: true);
        if (_shots == 0 && bar is { TotalWidth: > 0, Width: > 0 } seen) _beforeShot = (double)seen.Width / seen.TotalWidth;
        _shots++;
        run.Log.Add("farm.openingAttack", $"shot={_shots} star={FarmView.Star} hp={bar?.FillText ?? "-"}");
        BasicHit(scene, run);
        _pullAt = run.NowMs + observeMs;
    }

    private bool ApproachWithoutRanged(Frame frame, Scene scene, RunContext run, long now, bool room, CancellationToken cancel)
    {
        _stopChase |= Orbiting(scene, now);
        var opening = FarmGuard.Melee(room, _stopChase, _pullUntil - now,
            now >= _meleeProbeAt || _timing.Strafed);
        if (opening == MeleeOpening.Leave) return LeavePull(scene, run, true);
        if (!_jumped && opening != MeleeOpening.Finish && FarmView.Star is { } star &&
            FarmGuard.HighTarget(star.X, star.Y))
        {
            StopStep(run);
            _jumped = true;
            Act(run, scene, new(InputKind.Tap, Settings.Bindings["jump"], 70), 0);
            _meleeProbeAt = _pullAt = run.NowMs + 120;
            run.Log.Add("farm.highTarget");
            return true;
        }
        if (opening == MeleeOpening.Approach && !TargetAboveView)
        {
            if (CentreEnemy(frame, scene, run, true, cancel)) return true;
            if (StepToward(frame, scene, run, cancel, 280)) return true;
        }
        if (!_timing.CanAttack(frame.CapturedMs, run.NowMs)) return true;
        StopStep(run);
        bool final = opening == MeleeOpening.Finish;
        OpeningHit(scene, run, final ? 200 : 80);
        _meleeProbeAt = now + FarmGuard.ProbeIntervalMs;
        if (final) _pullUntil = _pullAt;
        return true;
    }

    private void RequestSlot(int slot, int active, Scene scene, RunContext run, string message)
    {
        string key = slot.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Act(run, scene, new(InputKind.Tap, key, 100), 0);
        run.MarkPulse();
        run.Log.Add(message, $"wanted={key} active={active}");
    }

    // Returning false hands a verified bar to the rotation on this same frame.
    private bool Pull(Frame frame, Scene scene, RunContext run, int? targetWidth, CancellationToken cancel)
    {
        long now = run.NowMs;
        int slot = _plan!.PullSlot;
        if (FarmGuard.PullComplete(targetWidth, slot != 0, _shots, frame.CapturedMs, _pullAt,
                _beforeShot, targetWidth.HasValue ? FarmView.Enemy(matchStar: true) : null) ||
            _shots == 0 && _switchTries == 0 && targetWidth >= FarmGuard.CloseWidth)
        {
            if (_relock.Awaiting) run.Log.Add("farm.lockRestored");
            if (!FarmGuard.DistantAtEdge(_edge, targetWidth.GetValueOrDefault())) return false;
            cancel.ThrowIfCancellationRequested();
            if (!IsCurrent(frame)) return true;
            return LeavePull(scene, run, true, distant: true);
        }
        if (frame.Sequence == _lastDecision)
        {
            if (now >= _pullUntil) return LeavePull(scene, run, false);
            return true;
        }
        _lastDecision = frame.Sequence;
        bool due = frame.CapturedMs >= Math.Max(Math.Max(_pullAt, _timing.StepUntil), _switchAt + 650);
        if (due) _boundaryAfter = 0;
        if (!ObserveBoundary(frame, scene, run, cancel)) return true;
        bool locked = ConfirmFarmLock(frame);
        cancel.ThrowIfCancellationRequested();
        if (!IsCurrent(frame)) return true;
        bool done = now >= _pullUntil || slot != 0 && _shots >= (_edge ? 2 : 4) && frame.CapturedMs >= _pullAt;
        if (done) return LeavePull(scene, run, locked);
        // A switch animation briefly hides both the lock and the active badge.
        bool ranged = _shots == 0 && slot > 0;
        int active = ranged ? PartyHealth.Active(frame) : 0;
        var selection = ranged ? FarmGuard.SelectPull(slot, active, _switchTries, frame.CapturedMs - _switchAt)
            : PullSelection.Ready;
        if (selection == PullSelection.Wait) return true;
        if (selection == PullSelection.Unconfirmed)
        {
            LogSlot(run, slot, active);
            return LeavePull(scene, run, locked);
        }
        if (locked) _pullLostAt = null;
        if (Reacquire(frame, scene, run, locked)) return true;
        if (!locked)
        {
            _pullLostAt ??= frame.CapturedMs;
            if (frame.CapturedMs - _pullLostAt < 350) return true;
            return LeavePull(scene, run, false);
        }
        // A flying target can leave the view during a held step, before the next shot.
        bool high = TargetAboveView;
        if (slot != 0 && Orbiting(scene, now))
        {
            _stopChase = true;
            run.Log.Add("farm.holdPosition", "pull=true reason=turn");
        }
        if (_stepKey != null && high) LostStep(run, "high");
        if (_stopChase) StopStep(run);
        CheckStrafe(run);
        if (!due) return true;
        if (selection == PullSelection.Request)
        {
            RequestSlot(slot, active, scene, run, "farm.pulling");
            _switchTries++;
            _switchAt = run.NowMs;
            return true;
        }
        var point = _station!;
        var area = point.Station!;
        bool room = ClearStep(scene, run, 4);
        bool measured = _positionFrame == frame.Sequence && (scene.CameraDeg ?? scene.HeadingDeg).HasValue;
        if (slot == 0) return !measured || ApproachWithoutRanged(frame, scene, run, now, room, cancel);
        _edge |= measured && !room || _positionFrame == frame.Sequence && area.Inner == null && area.Soft > 0 &&
            run.Live.Pose is { } here && here.DistanceTo(point.Position) >= .78 * area.Soft;
        // The lock reaches farther than the weapon. Never chain two steps
        // between attempts, even if the preceding step was lateral.
        if (_shots > 0 && !_timing.Moved && !_stopChase && !_edge && CentreEnemy(frame, scene, run, true, cancel)) return true;
        int ms = FarmGuard.PullStepMs(_shots, _timing.Moved, _edge, high, _stopChase);
        if (room && ms > 0 && StepToward(frame, scene, run, cancel, ms)) return true;
        if (!_timing.CanAttack(frame.CapturedMs, run.NowMs)) return true;
        if (ranged) run.Log.Add("farm.pullReady", $"active={active}");
        StopStep(run);
        OpeningHit(scene, run, targetWidth is > 0 and < FarmGuard.CloseWidth ? 480 : 240);
        return true;
    }

    // Large changes while moving forward indicate that lock-on has turned us around the enemy.
    private bool Orbiting(Scene scene, long now)
    {
        if (scene.HeadingDeg is not { } heading || _stepKey != Settings.Bindings["forward"]) return false;
        double change = Math.Abs(Geometry.Turn(_lastHeading ?? heading, heading));
        _lastHeading = heading;
        if (now - _lastSpinAt >= 650) _spin = 0;
        if (change < 5) return false;
        _lastSpinAt = now;
        _spin += change;
        return change >= 26 || _spin >= 55;
    }

    private bool PrepareAttack(Frame frame, Scene scene, BattleReading hud, RunContext run, long now, CancellationToken cancel)
    {
        if (_checkEntry)
        {
            _checkEntry = false;
            if (_sequence.RequestEntry(_plan!, hud, now))
            {
                RequestSlot(_plan!.AfterPull, hud.Active, scene, run, "farm.pullNextAction");
                return true;
            }
        }
        if (_positionFrame != frame.Sequence) return frame.CapturedMs < _timing.StepUntil;
        if (!ConfirmFarmLock(frame))
        {
            LostStep(run);
            return false;
        }
        if (FarmView.Star is { } star)
        {
            _wideStar = FarmGuard.StarRadiusSquared(star.X, star.Y) > 1;
            if (FarmGuard.AboveView(star.X, star.Y))
            {
                LostStep(run, "high");
                return false;
            }
        }
        if (FarmView.Enemy(matchStar: true) is not { } bar || !IsCurrent(frame))
        {
            StopStep(run);
            return false;
        }
        if (bar.RequiresLock)
        {
            StopStep(run);
            _damage.Reset();
            return false;
        }
        if (_stepKey != null)
        {
            bool orbit = Orbiting(scene, now);
            if (!orbit && frame.CapturedMs < _timing.StepUntil) return true;
            if (orbit) run.Log.Add("farm.holdPosition", "pull=false reason=turn");
            StopStep(run);
            return false;
        }
        // A small bar can still be in range. Allow one correction and then
        // require fresh attacks before any further forward movement.
        if (_timing.Moved) return false;
        bool missed = _damage.Missed(now, bar.Width, bar.TotalWidth);
        CombatGround.Health(bar.Width, bar.TotalWidth);
        if (missed && CombatGround.Stalled)
        {
            run.Log.Add("farm.pathBlocked");
            return LeavePull(scene, run, true);
        }
        return CentreEnemy(frame, scene, run, missed, cancel) ||
            missed && StepToward(frame, scene, run, cancel, 280);
    }
}
