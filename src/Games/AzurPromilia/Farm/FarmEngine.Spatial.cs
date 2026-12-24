using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia.Farm;

public sealed partial class FarmEngine
{
    private bool _departure;
    private FlightHeight? _height;
    private readonly VerticalMotion _vertical = new();
    private long _groundAt, _verticalAt;
    private double? _launchClearance;
    private double? _ground, _plannedZ, _departureZ, _goalZ;
    private int _goalIndex = -1;
    private int _adjustments;

    private void ConfigureFlight()
    {
        _game.Spatial.Requested |= SpatialFields.Panel;
        _height = FlightHeight.Attach(_game.Spatial, _game.Speed);
    }

    private void ObserveSpeed(Frame frame, Scene scene, RunContext run, CancellationToken token)
    {
        _height?.Advance(frame.CapturedMs);
        var (food, sample) = _game.Hud.Observe(frame, scene, token, calibrating: true,
            cruising: _mode == Mode.Travel && _keys.Forward && _keys.ForwardHeldMs(run) >= 1200,
            lightEffect: _slotTwo || frame.CapturedMs - _scanSwitchAt < 1200);
        if (food is { } ratio) _game.Speed.Food(ratio);
        if (sample is { } p && _game.Speed.Observe(p.At, p.Speed, DateTimeOffset.UtcNow))
            run.Log.Add("nav.flightSpeed", $"line={_route.Id} panel={p.Speed} base={_game.Speed.Estimate?.Base} stacking={_game.Speed.Estimate?.Stacking}");
    }

    private double? GoalZ(int index)
    {
        if (index == _goalIndex) return _goalZ;
        var point = _route.Points[index];
        _goalIndex = index;
        return _goalZ = _game.Spatial.TargetZ(point);
    }

    private bool FreshFix(long now, long since) => _located && _picture is { } frame && _game.IsCurrent(frame) &&
        frame.CapturedMs == _lastFixAt && FarmGuard.LaunchFix(now, _lastFixAt, since);

    private double? LaunchFloor() => _game.LaunchGround(_here, _departure ? _route.Points[0] : null);

    private bool RecordGround(RunContext run)
    {
        // Every launch, including retries after a fight, starts from this measured XY.
        _groundAt = _lastFixAt;
        _ground = !_flying && !run.Live.Mounted ? LaunchFloor() : null;
        return _ground is double z && double.IsFinite(z);
    }

    private FarmStep BeginFlight(RunContext run, long now, bool recovery)
    {
        // The optional first Z is a target, never a launch measurement.
        bool airArrival = CheckingArrival && _flying;
        double? floor = airArrival ? LaunchFloor()
            : now - _groundAt is >= 0 and <= 3500 ? _ground : null;
        if (floor is not double z || !double.IsFinite(z))
            return Failed(run, "nav.heightUnavailable");
        if (!airArrival) _game.Speed.Launch(_groundAt);
        var launch = FlightHeight.Begin(_height, z, airArrival);
        _plannedZ = launch.Start;
        if (_departure)
        {
            var origin = _route.Points[0];
            _departureZ = origin.Vertical == null ? _plannedZ + launch.Lift : GoalZ(0);
            if (_departureZ.HasValue && _plannedZ is double start)
                _departureZ = FlightHeight.DepartureGoal(_departureZ, start, launch.Lift, z);
        }
        // After landing the previous waypoint's planned clearance no longer exists.
        _launchClearance = null;
        if (!_departure && _here.DistanceTo(_route.Points[_index].Position) > _route.Points[_index].Radius)
        {
            if (_game.Spatial.Peak(_here, _route.Points[_index].Position) is not double peak)
                return Failed(run, "nav.heightUnavailable");
            _launchClearance = peak + 6;
        }
        run.Log.Add("nav.flightHeight", $"line={_route.Id} point={(_departure ? 1 : _index + 1)} event=launch air={airArrival} " +
            $"XY={_here.X:F1},{_here.Y:F1} floor={z:F2} start={_plannedZ:F2} lift={launch.Lift:F2} departureZ={_departureZ:F2} clearance={_launchClearance:F2}");
        _ground = null;
        _mode = recovery ? Mode.Recover : Mode.Travel;
        if (!recovery) ResetPoint(now);
        return FarmStep.Running;
    }

    private void InterruptHeight(long now, RunContext? run = null)
    {
        if (_vertical.Pending) run?.Send(Drop(_vertical.Ascending ? "jump" : "descend"));
        _ground = null;
        _vertical.Interrupt(now);
        _height?.Reset(); // Continue only the scheduled remainder, without absolute corrections.
    }

    private void EndFlight(RunContext run, long now)
    {
        InterruptHeight(now, run);
        _vertical.Cancel();
        _verticalAt = 0;
        _departure = false;
        _departureZ = null;
        _plannedZ = null;
    }

    // Hold stationary so even a short or vertical-only leg uses the calibrated stop rates.
    // XY is checked separately on a measured fix, after the vertical lease has expired.
    private FarmStep? AdjustHeight(RunContext run, bool reached)
    {
        long now = run.NowMs;
        if (!_airborne)
        {
            // The normal mount path runs before this check. Combat may briefly block it.
            _keys.Stop(run);
            return now - _pointStartedAt > _settings.WaypointTimeoutS * 1000
                ? Failed(run, "nav.launchFailed") : FarmStep.Running;
        }
        if (!_flying)
        {
            _keys.Stop(run);
            InterruptHeight(now, run);
            return FarmStep.Running;
        }
        var point = _route.Points[_departure ? 0 : _index];
        bool newTarget = !_departure && _goalIndex != _index;
        double? goal = _departure ? _departureZ : GoalZ(_index);
        double? predicted = _height?.Read(now).Z;
        if (goal is not double target || (predicted ?? _plannedZ) is not double start)
            return Failed(run, "nav.heightUnavailable", $"point={(_departure ? 1 : _index + 1)} goal={goal:F2} predicted={predicted:F2} planned={_plannedZ:F2}");
        bool inside = _departure ? _here.DistanceTo(point.Position) <= point.Radius : reached;
        if (_launchClearance is double clearance)
        {
            if (inside && _verticalAt == 0) _launchClearance = null;
            else target = Math.Max(target, clearance);
        }
        double delta = target - start;
        if (run.Live.Height is { } observation && observation.AtMs == _picture?.CapturedMs)
            run.Update(run.Live with { Height = observation with { TargetZ = target } });
        if (newTarget)
            run.Log.Add("nav.flightTarget", $"line={_route.Id} point={_index + 1} id={point.PointId} goal={goal:F2} target={target:F2} start={start:F2} precise={predicted.HasValue} delta={delta:F2}");
        if (_departure && !inside) return Failed(run, "nav.originFar");
        if (_vertical.Pending && !_vertical.Ascending && !inside)
        {
            // Drift or a new fix after interruption: re-enter the circle before resuming the remainder.
            run.Send(Drop("descend"));
            _vertical.Interrupt(now);
            _height?.Release(now);
            if (_vertical.Pending) return null;
        }
        if (_verticalAt == 0)
        {
            if (VerticalMotion.Plan(_game.Speed, now, delta, point.Vertical?.Tolerance ?? .1,
                _adjustments, !inside) is not { } plan)
                return Failed(run, "nav.heightUnavailable", $"point={(_departure ? 1 : _index + 1)} target={target:F2} delta={delta:F2} adjustments={_adjustments} inside={inside}");
            if (plan.Seconds == 0)
            {
                if (!_departure) return null;
                _departure = false;
                _adjustments = 0;
                return FarmStep.Running;
            }
            _vertical.StartDistance(plan);
            _verticalAt = now;
            _adjustments++;
            run.Log.Add("nav.flightHold", $"point={(_departure ? 1 : _index + 1)} precise={predicted.HasValue} target={target:F2} delta={delta:F2} hold={plan.Seconds:F3}s");
        }
        else if (_vertical.Pending && predicted.HasValue && _vertical.Reached(delta))
        {
            run.Send(Drop(_vertical.Ascending ? "jump" : "descend"));
            _vertical.Cancel();
        }
        int ms = _vertical.Pulse(now);
        if (ms > 0)
        {
            _keys.Stop(run);
            _stuck.Pause(now / 1000d);
            bool up = _vertical.Ascending;
            run.Send(Hold(up ? "jump" : "descend", ms));
            _vertical.TrackHold(_height, now, ms);
            run.Status(up ? "nav.ascend" : "nav.descend");
            return FarmStep.Running;
        }
        _height?.Release(now);
        _pointStartedAt += now - _verticalAt;
        _verticalAt = 0;
        _lastTickAt = now;
        _plannedZ = target;
        return FarmStep.Running;
    }
}
