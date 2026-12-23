using Apap.Core;
using Apap.Games.AzurPromilia.Base;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

public sealed partial class TimedFlight
{
    private readonly FlightTerrain? _terrain;
    private FlightPin? _pin;
    private bool _pinOutstanding, _initialTried, _manual, _measuringResume;
    private double? _returnZ, _launchZ;
    private WorldPoint? _lastFlightFix, _returnPoint, _liftPoint, _correctionPoint;
    private long _stableSince, _relaunchAt, _settleUntil;
    private readonly VerticalMotion _correction = new();
    private double? _correctedZ;
    private bool _missedReading;
    private FlightPin? _sample;
    private long _padSince;
    private WorldPoint? _padFix;
    private readonly FlightHeight _height;
    private AltitudeMode _actionMode;

    private async ValueTask Launch(Frame frame, Scene scene, RunContext run, CancellationToken token)
    {
        if (await TakeoffTiming.LaunchAsync(_game, frame, scene, run, token).ConfigureAwait(false))
            run.Log.Add("nav.takeoff", $"site={(_relaunchAt != 0 ? "return" : "start")} tapMs={TakeoffTiming.TapMs} gapMs={TakeoffTiming.IntervalMs - TakeoffTiming.TapMs} finalMs={TakeoffTiming.HoldMs}");
    }

    // Explicit pause and persisted checkpoints are the only callers. Scanner reviews and ordinary
    // localization loss do not request a new launch or change which waypoint owns the action.
    public void ResumeFlight(WorldPoint? checkpoint)
    {
        if (_terrain == null) return;
        if (!_game.Settings.RejoinFlight || _target == null ||
            _target.Travel != Travel.Air && !_finishAfterVertical && !_arrived) return;
        _returnPoint ??= _lastFlightFix ?? checkpoint ?? _route.Points[Math.Max(0, _index - 1)].Position;
        _movement.LastClimb = null;
        _movement.Returning = true;
        _position.ReacquireNear(_returnPoint.Value);
    }

    private void InterruptRecovery(RunContext? run)
    {
        if (_terrain == null) return;
        if (_pin is { Outstanding: true })
        {
            _pinOutstanding = true;
            run?.Log.Add("nav.pinRetained", _pin.Progress);
        }
        if (_pin != null && run != null)
        {
            run.Log.Add("nav.pinMiss", $"interrupted={run.Live.Status} page={run.Live.Page} overlay={run.Live.Overlay} {_pin.Progress}");
        }
        _pin = _sample = null;
        _relaunchAt = _stableSince = _settleUntil = _padSince = 0;
        _padFix = null;
        _launchZ = _returnZ = _correctedZ = null;
        _liftPoint = _correctionPoint = null;
        _missedReading = false;
        _correction.Clear();
    }

    private double RemainingLift => _vertical.RemainingMeters;
    private double? EstimatedZ => _height.Z;

    private bool Measure(WorldPoint here, RunContext run, bool resume)
    {
        if (_game.Pin is not { } vision || _pinOutstanding || _terrain!.Floor(here) == null)
        {
            run.Log.Add(_pinOutstanding ? "nav.pinRetained" : "nav.pinMissing");
            return false;
        }
        _movement.Halt(run, true, releaseAll: true);
        _movement.Reset();
        _game.Scanner?.Reset();
        _game.Navigation.Reset();
        _wasControlling = false;
        _measuringResume = resume;
        _pin = new(_game, _terrain, here, EstimatedZ, run.NowMs, vision);
        return true;
    }

    private async ValueTask<Arrival> ReadAltitude(Frame frame, Scene scene, RunContext run, CancellationToken token)
    {
        var pin = _pin!;
        try
        {
            if (!await pin.Advance(frame, scene, run, token).ConfigureAwait(false)) return Arrival.Approaching;
        }
        catch (Exception e) when (e is OpenCvSharp.OpenCVException or IOException or TimeoutException)
        {
            run.Log.Add("nav.pinMiss", e.GetType().Name);
        }
        if (pin.Outstanding)
        {
            run.Log.Add("nav.pinRetained", pin.Progress);
            _pinOutstanding = true;
        }
        _pin = null;
        _game.Navigation.Reset();
        if (pin.Measured != null) _sample = pin;
        else
        {
            run.Log.Add("nav.pinMiss", pin.Progress);
            _missedReading = _measuringResume;
        }
        if (scene.Page != "ap.world") _position.Reset(null);
        return Arrival.Approaching;
    }

    private Arrival Review(RunContext run, string reason)
    {
        _movement.Halt(run, false, releaseAll: true);
        _manual = true;
        run.Update(run.Live with
        {
            Status = "nav.returnManual",
            Prediction = null,
            RejoinHeight = EstimatedZ,
            Rejoin = _returnPoint is { } q ? run.Live.Pose is { } p ? [p, q] : [q] : null
        });
        double? distance = _returnPoint is { } point ? run.Live.Pose?.DistanceTo(point) : null;
        run.Log.Add("nav.returnManual", $"reason={reason} XY={_returnPoint?.X:F1},{_returnPoint?.Y:F1} " +
            $"Z={EstimatedZ:F1} d={distance:F1} remaining={RemainingLift:F1}m");
        return Arrival.Review;
    }

    private Arrival Correct(WorldPoint here, double measured, double target, RunContext run)
    {
        bool resume = _returnPoint != null;
        double hold = Altitude.Hold(_game.Speed, target - measured, run.NowMs, _game.Hud.Sprinting);
        if (!double.IsFinite(hold) || Math.Abs(hold) > (resume ? 15 : 6) ||
            hold != 0 && !_terrain!.CanAdjust(here, measured, target))
        {
            if (resume) return Review(run, "verticalClearance");
            run.Log.Add("nav.pinMiss");
            return Arrival.Approaching;
        }
        run.Log.Add("nav.correctZ", $"Z={measured:F1} -> {target:F1} hold={hold:F2}s speed={_game.Speed.Effective(run.NowMs):F0} " +
            $"panel={_game.Speed.Estimate?.Panel.ToString() ?? "fallback"}");
        _correctionPoint = here;
        _correctedZ = hold == 0 ? measured : target;
        if (hold != 0) _correction.Start(hold);
        _settleUntil = 0;
        return Arrival.Approaching;
    }

    private async ValueTask<Arrival?> RecoverHeight(Frame frame, Scene scene, WorldPoint here,
        RunContext run, CancellationToken token)
    {
        long now = run.NowMs;
        bool resume = _returnPoint.HasValue;
        if (!resume && scene.Flying) _lastFlightFix = here;
        if (_correctedZ is { } corrected)
        {
            if (!scene.Flying || !_game.Foreground || here.DistanceTo(_correctionPoint!.Value) > 3)
            {
                run.Release();
                InterruptRecovery(run);
                return resume ? Review(run, "correctionInterrupted") : Arrival.Approaching;
            }
            if (_correction.Pending)
            {
                int ms = _correction.Pulse(now);
                if (ms > 0)
                {
                    run.Send(new(InputKind.Hold, _game.Settings.Bindings[_correction.Ascending ? "jump" : "descend"], ms));
                    run.Status("nav.correctZ");
                    return Arrival.Approaching;
                }
                _settleUntil = now + 400;
            }
            if (now < _settleUntil || frame.CapturedMs < _settleUntil) return Arrival.Approaching;
            _correctedZ = null;
            if (resume) _returnZ = corrected;
            else _height.Correct(corrected);
        }
        if (_sample is { } sample)
        {
            _sample = null;
            if (!scene.Flying || !_game.Foreground || here.DistanceTo(sample.Player) > 2.5)
                return resume ? Review(run, "sampleMoved") : Arrival.Approaching;
            double measured = sample.Measured!.Value;
            if (!_height.Calibrated && !resume)
            {
                // Establish the datum from an uninterrupted early leg, never from a player's detour.
                _height.Correct(measured);
                run.Log.Add("nav.flightDatum", $"Z={measured:F1} origin={_height.Origin:F1}");
                return Arrival.Approaching;
            }
            if (EstimatedZ is not { } z) return resume ? Review(run, "noDatum") : Arrival.Approaching;
            return Correct(here, measured, z, run);
        }
        if (!resume && _movement.LastClimb is { } obstacle && !_movement.Recovering &&
            _target is { } goal)
        {
            if (!_game.Foreground || _rotation.Settling(now)) return Arrival.Approaching;
            bool near = !scene.Flying || here.DistanceTo(goal.Position) <= goal.Radius + _movement.Speed;
            if (!near && EstimatedZ is { } altitude && _terrain!.SeekingPad(obstacle, here, altitude)) return null;
            _movement.Halt(run, true, releaseAll: true);
            _movement.Reset();
            _movement.LastClimb = null;
            _movement.Returning = true;
            _returnPoint = here;
            _stableSince = now;
            _lastFlightFix = here;
            run.Log.Add("nav.flightRemeasure", $"point={_index+1} target={EstimatedZ:F1}");
            return Arrival.Approaching;
        }
        if (resume) return await ReturnToLeg(frame, scene, here, run, token).ConfigureAwait(false);
        if (_vertical.Pending || _arrived || _finishAfterVertical || _target?.Travel != Travel.Air ||
            !_game.Foreground || _pinOutstanding) return null;
        if (!scene.Flying || _rotation.Settling(now)) return null;
        if (!_game.Settings.CalibrateFlight && !_game.Settings.RejoinFlight) return null;
        if (_height.Calibrated || _initialTried) return null;
        _initialTried = true;
        return Measure(here, run, false) ? Arrival.Approaching : null;
    }

    private async ValueTask<Arrival> ReturnToLeg(Frame frame, Scene scene, WorldPoint here,
        RunContext run, CancellationToken token)
    {
        var point = _returnPoint!.Value;
        long now = run.NowMs;
        if (!_game.Foreground) return Arrival.Approaching;
        if (_stableSince == 0) _stableSince = now;
        if (now - _stableSince < 550)
        {
            run.Status("nav.checkFlight");
            return Arrival.Approaching;
        }
        double distance = here.DistanceTo(point);
        if (_manual && scene.Flying && distance <= 4 && _planner.Clear(here, point)) return Joined(run);
        _manual = false;
        if (_missedReading) return Review(run, "pinMiss");
        if (distance > 80) return Review(run, "tooFar");
        if (!_planner.Clear(here, point)) return Review(run, "fence");
        if (EstimatedZ is not { } target) return Review(run, "noDatum");
        if (_returnZ is { } height)
        {
            if (!scene.Flying) return Review(run, "flightLost");
            if (distance <= 3) return Joined(run);
            if (!_terrain!.Approach(here, point, height)) return Review(run, "approach");
            var back = new Waypoint(point.X, point.Y, Radius: 3, Travel: Travel.Air);
            var drive = _movement.Advance(frame, scene, back, here, false, run, token);
            return drive is DriveResult.Moving or DriveResult.Arrived ? Arrival.Approaching : Review(run, drive.ToString());
        }
        if (_relaunchAt != 0)
        {
            if (!scene.Flying) return now - _relaunchAt < 3500 ? Arrival.Approaching : Review(run, "launchTimeout");
            if (here.DistanceTo(_liftPoint!.Value) > 3) return Review(run, "launchDrift");
            _game.Speed.Launch(_relaunchAt);
            _relaunchAt = 0;
            return Correct(here, _launchZ!.Value + Altitude.TakeoffHeight, target, run);
        }
        if (scene.Flying)
        {
            if (distance > 3 && !_terrain!.Approach(here, point, target)) return Review(run, "approach");
            return Measure(here, run, true) ? Arrival.Approaching : Review(run, "pinUnavailable");
        }
        if (scene.Mounted || now - _stableSince < 1800)
            return now - _stableSince < 1800 ? Arrival.Approaching : Review(run, "mounted");

        var terrain = _terrain!;
        if (_liftPoint == null && (terrain.Landing(terrain.CellAt(here)) == null ||
            distance > 3 && !terrain.Approach(here, point, target)))
        {
            var s = terrain.SceneAt(here);
            _liftPoint = terrain.Candidates(s.X, s.Y, 8).Where(p => p.Height + Altitude.TakeoffHeight <= target)
                .Select(p => terrain.World(p.X, p.Z))
                .Where(p => here.DistanceTo(p) <= 20 && _planner.Clear(here, p) && terrain.Walk(here, p)
                    && _planner.Clear(p, point) && terrain.Approach(p, point, target))
                .Cast<WorldPoint?>().FirstOrDefault();
            if (_liftPoint == null) return Review(run, "noPad");
        }
        if (_liftPoint is { } pad && here.DistanceTo(pad) > 1.5)
        {
            _padFix = null;
            if (!terrain.Walk(here, pad) || !_planner.Clear(here, pad)) return Review(run, "padBlocked");
            var walk = _movement.Advance(frame, scene, new(pad.X, pad.Y, Radius: 1.5), here, false, run, token);
            return walk == DriveResult.Moving ? Arrival.Approaching : Review(run, walk.ToString());
        }
        _movement.Halt(run, true);
        _movement.Reset();
        if (!StablePosition(here, frame.CapturedMs)) return Arrival.Approaching;
        if (terrain.Landing(terrain.CellAt(here)) is not { } ground || target < ground.Height + Altitude.TakeoffHeight ||
            distance > 3 && !terrain.Approach(here, point, target) ||
            Altitude.Hold(_game.Speed, target - ground.Height - Altitude.TakeoffHeight, now, _game.Hud.Sprinting) > 15)
            return Review(run, "launchClearance");
        _liftPoint = here;
        _launchZ = ground.Height;
        run.Log.Add("nav.returnLaunch", $"XY={here.X:F1},{here.Y:F1} ground={ground.Height:F1} target={target:F1}");
        run.Status("nav.returnLaunch");
        _relaunchAt = now;
        await Launch(frame, scene, run, token).ConfigureAwait(false);
        return Arrival.Approaching;
    }

    private bool StablePosition(WorldPoint here, long capturedMs)
    {
        if (_padFix == null || _padFix.Value.DistanceTo(here) > .8)
        {
            _padFix = here;
            _padSince = capturedMs;
        }
        return capturedMs - _padSince >= 400;
    }

    private Arrival Joined(RunContext run)
    {
        _movement.Halt(run, true);
        _movement.Reset(newTarget: true);
        _movement.Returning = false;
        double remainder = RemainingLift;
        // A manual rejoin supplies XY only. A measured return can also refine the unfinished target.
        if (!_manual && _returnZ is double actual && _height.Calibrated)
        {
            _height.Correct(actual);
            int owner = _finishAfterVertical ? _index : _index - 1;
            if (_vertical.Pending && owner >= 0 && _route.Points[owner] is { HoldTarget: not null } point &&
                TargetLift(point, owner, actual) is double left)
            {
                remainder = left;
            }
        }
        if (_vertical.Pending && _vertical.HasDisplacement)
        {
            if (!_game.Speed.FitsHold(remainder, _actionMode, run.NowMs, _game.Hud.Sprinting))
                return Skip(run, "nav.heightUnavailable");
            _vertical.Clear();
            if (Math.Abs(remainder) > .01)
                StartVertical(0, _actionMode, run, 0, residual: remainder);
        }
        _lastFlightFix = run.Live.Pose;
        string returnMode = _manual ? "manual" : _launchZ.HasValue ? "ground" : "air";
        run.Log.Add("nav.returned", $"point={_index+1} manual={_manual} mode={returnMode} Z={EstimatedZ:F1} remaining={remainder:F1}m endZ={EstimatedZ + remainder:F1}");
        _manual = false;
        _returnPoint = _liftPoint = null;
        _returnZ = null;
        _stableSince = 0;
        run.Update(run.Live with { Rejoin = null, RejoinHeight = null, Prediction = null, Status = "nav.returned" });
        return Arrival.Approaching;
    }
}
