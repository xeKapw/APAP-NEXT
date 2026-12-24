using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

public sealed partial class GroundTravel
{
    // Only a timed departure compiled onto the next air command can opt in.
    // Stationary command segments (chests) and XYZ use their own arrival semantics.
    private double? _legMeters;
    private bool MovingAction => Mixed && !Spatial && _target is
        { Travel: Travel.Air, AltitudeMode: AltitudeMode.Smooth, AltitudeSeconds: not 0 };
    private bool OwesMovingHold => MovingAction && (!_legMeters.HasValue || _vertical.Pending);

    private bool StartLeg(RunContext run, long now)
    {
        double seconds = _target!.AltitudeSeconds;
        if (_target.HoldMeters is double meters && !_game.Speed.FitsHold(meters, AltitudeMode.Smooth, now))
            return false;
        var action = _vertical.StartRoute(_game.Speed, now, seconds, AltitudeMode.Smooth,
            residual: _target.HoldMeters);
        _plannedZ += action.Meters;
        _legMeters = action.Meters;
        run.Log.Add("nav.flightHold", $"point={_index} mode=Smooth speed={_game.Speed.Effective(now):F0} ref={seconds:F3}s hold={action.Hold:F3}s estimate={action.Meters:F3}");
        return true;
    }

    private bool FollowLeg(Frame frame, Scene scene, RunContext run, DriveResult result, bool inRadius)
    {
        if (!OwesMovingHold) return true;
        long now = run.NowMs;
        int lease = _movement.FlightLease(_game, frame, scene, result, inRadius, now);
        if (lease > 0 && !_legMeters.HasValue && !StartLeg(run, now)) return false;
        _movement.FollowLift(_vertical, run, now, lease);
        return true;
    }

    // At a short stop the horizontal key is already released. Convert only the
    // outstanding displacement to a stationary hold before handing off the point.
    private Arrival FinishLeg(RunContext run)
    {
        if (!OwesMovingHold) return Arrival.Confirmed;
        long now = run.NowMs;
        if (!_legMeters.HasValue && !StartLeg(run, now)) return Skip(run, "nav.heightUnavailable");
        double left = _vertical.RemainingMeters;
        _legMeters = null;
        _vertical.Cancel();
        if (left == 0) return Arrival.Confirmed;
        _plannedZ -= left;
        return FinishDisplacement(run, left);
    }

    private bool StartStationaryHold(double seconds, RunContext run, double extra)
    {
        long at = run.NowMs;
        // Generated chest commands encode distances as reference seconds. Mixed input is authored time.
        double speed = _game.Speed.Effective(at);
        double? planned = _stationaryHold != null
            ? _stationaryHold(seconds, extra, speed)
            : VerticalMotion.StationaryHold(_game.Speed, at, seconds, extra, _game.Hud.Sprinting, Mixed);
        if (planned is not double hold || !double.IsFinite(hold) || Math.Abs(hold) > FlightSpeed.MaxHoldSeconds)
            return false;
        if (hold == 0) return true;
        if (Mixed)
            _plannedZ += _vertical.StartRoute(_game.Speed, at, seconds, AltitudeMode.Stop, extra).Meters;
        else _vertical.Start(hold);
        string source = _game.Speed.Estimate == null || _stationaryHold != null && speed is not (>= 300 and <= 2500)
            ? "reference" : "estimate";
        run.Log.Add("nav.flightHold", $"point={_index + 1} mode=Stop speed={speed:F2} speedSource={source} referenceSpeed={FlightSpeed.ReferencePanel} ref={seconds:F3}s hold={hold:F3}s extra={extra:F1}m");
        return true;
    }

    private Arrival FinishDisplacement(RunContext run, double meters)
    {
        long now = run.NowMs;
        if (!_game.Speed.FitsHold(meters, AltitudeMode.Stop, now))
            return Skip(run, "nav.heightUnavailable");
        var action = _vertical.StartRoute(_game.Speed, now, 0, AltitudeMode.Stop, residual: meters);
        _plannedZ += action.Meters;
        _finishAfterVertical = true;
        run.Log.Add("nav.flightHold", $"point={_index + 1} mode=Stop delta={meters:F3}m hold={action.Hold:F3}s");
        return Arrival.Approaching;
    }

    private Arrival FinishFlight(Waypoint point, RunContext run, double extra = 0)
    {
        if (Spatial) return AdjustSpatial(run, point) ?? Arrival.Confirmed;
        if (MovingAction) return FinishLeg(run);
        if (_commandLaunch == null || point.AltitudeSeconds == 0 && extra == 0) return Arrival.Confirmed;
        _movement.Halt(run, true);
        if (Mixed && point.HoldMeters is double meters) return FinishDisplacement(run, meters);
        if (!StartStationaryHold(point.AltitudeSeconds, run, extra)) return Skip(run, "nav.heightUnavailable");
        _finishAfterVertical = true;
        return Arrival.Approaching;
    }
}
