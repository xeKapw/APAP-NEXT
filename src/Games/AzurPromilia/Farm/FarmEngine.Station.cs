using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia.Farm;

public sealed partial class FarmEngine
{
    private bool Mixed => _route.Purpose == RoutePurpose.Mixed;
    private FarmPreset? EncounterOptions => Mixed ? _route.FarmOptions : null;
    private long _watchFrame = -1;
    private bool _walkingEntry;
    private PatrolRotation? _arrivalRotation;
    private long _scannedAt = -1;
    private bool _bossPoint, _bossEngaged, _bossPanel;
    private BossReading? _bossBar;
    private ShinyBossEvidence _bossEvidence;
    private WorldPoint _bossHit;
    public (WorldPoint Hit, WorldPoint End)? BossFinish { get; private set; }

    // The line has already reached this point with the patrol controller. No origin,
    // mount, travel or auto-advance state belongs to a borrowed station.
    public void BeginStation(RunContext run, int index, bool fight, PatrolRotation flight)
    {
        if (!Mixed || fight && _route.Points[index].Station?.Combat != "s")
            throw new DataError("route.purpose");
        _index = index;
        _bossPoint = fight && _route.Points[index].Station?.Mode == "boss";
        _bossEngaged = false;
        _bossEvidence = default;
        BossFinish = null;
        _mode = Mode.Land;
        _landNext = fight ? Next.FightHere : Next.Line;
        _landingScan = null;
        // A mounted TP and a transit dismount only need one radar refresh.
        _arrivalRotation = MixedRoute.SingleLandingScan(_route, index, fight) ? flight : null;
        _arrivalRotation?.BeginLanding();
        _notFlyingStreak = 0;
        _velocity = default;
        _lastFixMs = _lastFixAt = 0;
        _lastHere = run.Live.Pose;
        _hasVelocity = _located = _slotTwo = false;
        _idleReference = _bar = null;
        _script.Clear();
        _keys.Forget();
        run.Release();
        ResetLandingCheck();
        _walkingEntry = fight && !run.Live.Mounted && !run.Live.Flying;
        if (run.Live.Flying)
        {
            // Arrival already stopped forward input. Verify rest before the party scan.
            _landingScan = new(run.NowMs, run.NowMs, _party.Length, stopped: true);
            run.Status("farmShiny.landingScan");
        }
        else run.Status("farmShiny.landing");
    }

    private bool ObserveBoss(Frame frame, BossReading? hp)
    {
        bool current = _game.IsCurrent(frame);
        if (_bar is { FixedBar: false } || !current)
        {
            _bossEvidence.BreakObservation(current ? hp : null);
            return false;
        }
        if (hp is { } reading)
        {
            // A thin final strip can lose the generic combat contour. Keep the
            // native lock across the preceding bar so that continuation works.
            bool locked = _game.ConfirmFarmLock(frame);
            _bossEngaged |= (reading.Ratio > 0 || _bossPanel) && (_inCombat || locked);
            bool opening = _fight != Stage.Loop || frame.CapturedMs - _fightStartedAt <= BossOpening.WindowMs;
            _bossEvidence.Read(frame.CapturedMs, reading.Dots, reading.Ratio, _inCombat, locked, _combo,
                _bossPanel, opening);
            if (locked && _bossEvidence.Watching) _bossHit = _here;
            return locked && (reading.Ratio > 0 || _bossPanel);
        }
        _bossEvidence.Missing(frame.CapturedMs, _inCombat,
            _bossEvidence.Watching && _game.ConfirmFarmLock(frame), _combo);
        return false;
    }

    private FarmStep _afterUnlock;
    private FarmStep EndStation(RunContext run, FarmStep next = FarmStep.Done)
    {
        run.Release();
        _game.EndStation();
        _keys.Forget();
        _script.Clear();
        if (_mode == Mode.Fight && next is (FarmStep.Done or FarmStep.ReturnToStation))
        {
            _afterUnlock = next;
            _mode = Mode.Exit;
            run.Status("farmShiny.exitLock");
            return FarmStep.Running;
        }
        _mode = Mode.Origin;
        return next;
    }

    // A mixed S visit also watches for casualties on the walk between searches.
    public FarmStep? PartyResult(RunContext run, int previousRevivals)
    {
        if (Shiny != null) return FarmStep.Shiny;
        if ((_mode == Mode.Fight || Mixed) && _game.BattleError is { } error) return Failed(run, error);
        if (_game.Revivals == previousRevivals && _game.FallenParty == 0) return null;
        _vision.ResetConfirm();
        if (_game.Revivals > 3) return Failed(run, "farm.deathLimit");
        bool leaving = _mode == Mode.Exit;
        EndStation(run, FarmStep.RestartLine);
        if (!Mixed || _route.Points[0].Teleport != null || _game.FallenParty != 0) return FarmStep.RestartLine;
        _position.Reset(null);
        return leaving ? FarmStep.ReturnToStation : FarmStep.ReenterStation;
    }

    private CombatTiming _combatTiming;

    private FarmStep? CloseGap(RunContext run, long now, Target bar, CancellationToken cancel)
    {
        if (Mixed) _game.CombatGround.Health(bar.Width, bar.TotalWidth);
        if (now - _gapCloseAt < 1800 || _picture is not { } frame ||
            !_game.CanChase(frame, _combo) || !_game.IsCurrent(frame)) return null;
        if (Mixed && (!_located || !_yaw.HasValue || !_vision.Locked)) return null;
        if (!_combatTiming.CanMove(now)) return FarmStep.Running;
        _gapCloseAt = now;
        CombatMove move = new(0, 280);
        if (Mixed)
        {
            var ground = _game.CombatGround;
            if (ground.Stalled)
            {
                run.Log.Add("farm.pathBlocked");
                return LeaveFight(run, FightExit.Leashed);
            }
            var area = new CombatArea(_route.Points[_index], _route.Fences, _origin, _settings.MaxLeashM);
            var plan = ground.Plan(area, _here, _yaw!.Value, move, cancel);
            cancel.ThrowIfCancellationRequested();
            if (!_game.IsCurrent(frame)) return FarmStep.Running;
            if (plan == null)
            {
                ground.Blocked();
                return null;
            }
            move = plan.Value;
        }
        run.Send(Hold(move.Binding, move.Ms));
        _combatTiming.Step(run.NowMs + move.Ms, move.Side);
        if (Mixed) _game.CombatGround.Sent(_here, _yaw!.Value, move, _combatTiming.StepUntil);
        if (move.Detour) run.Log.Add("farm.combatStep", $"S key={move.Binding} ms={move.Ms} detour=True");
        return FarmStep.Running;
    }

    private FarmStep? StationBoundary(RunContext run)
    {
        var point = _route.Points[_index];
        var area = point.Station!;
        var limit = area.Limit(point.Position, _here, _route.Fences);
        if (limit != StationLimit.Inside && (_mode != Mode.Exit || _afterUnlock != FarmStep.ReturnToStation))
        {
            run.Log.Add(limit == StationLimit.Excluded ? "farm.exitZone" : "farm.back", _here.DistanceTo(point.Position).ToString("F1"));
            return EndStation(run, FarmStep.ReturnToStation);
        }
        return null;
    }

    // S normally scans after positioning. While verifying a casualty, scan first
    // so a confirmed special on the deciding frame takes precedence over healing.
    private bool WatchMixed(Frame frame, Scene scene, RunContext run)
    {
        // Keep the callback installed so ordinary stations still use the shared combat watch.
        if (_route.FindAction == "off") return false;
        if (_mode is not (Mode.Origin or Mode.Exit) && !_game.CheckingPartial) return false;
        if (frame.Sequence == _watchFrame) return false;
        _watchFrame = frame.Sequence;
        if (_position.InMap || scene is not { Page: "ap.world", Overlay: null } || !_vision.Prepare(frame))
        {
            _vision.ResetConfirm();
            return false;
        }
        var live = run.Live;
        var here = live.PoseCapture == frame.CaptureId && frame.CapturedMs - live.PoseMs is >= 0 and <= 500
            ? live.Pose : null;
        var scan = _game.Scanner is { } scanner ? scanner.ScanFarm(frame, scene, here, run) : default;
        if (scan.Reused)
        {
            _vision.ResetVotes();
            return false;
        }
        if (_vision.Watch(scan.Candidate, frame.CapturedMs, EncounterOptions) is not { Detected: true } hit) return false;
        _picture = frame;
        Found(run, hit, scan.Fix ?? here);
        return true;
    }
}
