using Apap.Core;
using Apap.Games.AzurPromilia.Base;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

public sealed partial class TimedFlight
{
    private readonly FlightTerrain? _terrain;
    private readonly FlightReturn? _return;
    private readonly FlightHeight _height;
    private WorldPoint? _lastFlightFix;
    private bool _initialTried;
    private long _nextPadCheck;
    private AltitudeMode _actionMode;

    private async ValueTask Launch(Frame frame, Scene scene, RunContext run, CancellationToken token)
    {
        if (await TakeoffTiming.LaunchAsync(_game, frame, scene, run, token).ConfigureAwait(false))
            run.Log.Add("nav.takeoff", $"site=start tapMs={TakeoffTiming.TapMs} gapMs={TakeoffTiming.IntervalMs - TakeoffTiming.TapMs} finalMs={TakeoffTiming.HoldMs}");
    }

    private double RemainingLift => _vertical.RemainingMeters;
    private double? EstimatedZ => _height.Z;

    private async ValueTask<Arrival?> RecoverHeight(Frame frame, Scene scene, WorldPoint here,
        RunContext run, CancellationToken token)
    {
        var recovery = _return!;
        if (recovery.Point != null)
        {
            var result = await recovery.Advance(frame, scene, here, run, token).ConfigureAwait(false);
            if (recovery.Pin != null) _wasControlling = false;
            return result == Arrival.Confirmed ? Joined(run) : result;
        }
        if (scene.Flying) _lastFlightFix = here;
        if (recovery.TakeSample(here, scene, run) is double measured)
        {
            _height.Correct(measured);
            run.Log.Add("nav.flightDatum", $"Z={measured:F1} origin={_height.Origin:F1}");
            return Arrival.Approaching;
        }
        if (_movement.LastClimb is { } obstacle && !_movement.Recovering && _target is { } goal)
        {
            if (!_game.Foreground || _rotation.Settling(run.NowMs)) return Arrival.Approaching;
            bool near = !scene.Flying || here.DistanceTo(goal.Position) <= goal.Radius + _movement.Speed;
            if (!near && EstimatedZ is { } altitude && _terrain!.SeekingPad(obstacle, here, altitude)) return null;
            return Remeasure(here, run);
        }
        if (_height.Origin != null || _initialTried || _vertical.Pending || _arrived || _finishAfterVertical ||
            _target?.Travel != Travel.Air || !_game.Foreground || recovery.Retained || !scene.Flying ||
            _rotation.Settling(run.NowMs) || !_game.Settings.CalibrateFlight && !_game.Settings.RejoinFlight ||
            _game.Pin == null || run.NowMs < _nextPadCheck) return null;
        // An ambiguous takeoff may not have a flag site until we leave the cliff.
        _nextPadCheck = run.NowMs + 1500;
        if (!_terrain!.PinCandidates(here, null, initial: true).Any()) return null;
        if (!recovery.Measure(here, run, initial: true)) return null;
        _initialTried = true;
        _wasControlling = false;
        return Arrival.Approaching;
    }

    private Arrival Remeasure(WorldPoint here, RunContext run)
    {
        _movement.Halt(run, true, releaseAll: true);
        _movement.Reset();
        _return!.Begin(here, EstimatedZ);
        run.Log.Add("nav.flightRemeasure", $"point={_index+1} target={EstimatedZ:F1}");
        return Arrival.Approaching;
    }

    private Arrival Joined(RunContext run)
    {
        double remainder = RemainingLift;
        // A manual rejoin supplies XY only. A measured return can also refine the unfinished target.
        if (_return!.Actual is double actual && _height.Calibrated)
        {
            _height.Correct(actual);
            int owner = _finishAfterVertical ? _index : _index - 1;
            if (_vertical.Pending && owner >= 0 && _route.Points[owner] is { HoldTarget: not null } point &&
                TargetLift(point, owner, actual) is double left)
            {
                remainder = left;
            }
            run.Log.Add("nav.flightHeight", $"line={_route.Id} point={_index + 1} event=rejoin mode=timed z={actual:F2} remaining={remainder:F3}");
        }
        if (_vertical.Pending && _vertical.HasDisplacement)
        {
            if (!_game.Speed.FitsHold(remainder, _actionMode, run.NowMs))
                return Skip(run, "nav.heightUnavailable");
            _vertical.Clear();
            if (Math.Abs(remainder) > .01)
                StartVertical(0, _actionMode, run, 0, residual: remainder);
        }
        _lastFlightFix = run.Live.Pose;
        return Arrival.Approaching;
    }
}
