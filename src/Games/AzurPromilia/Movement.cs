using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

public enum DriveResult { Moving, Arrived, Blocked, NoPath, Reanchor }

/// <summary>Closed-loop ground steering. Only measured points advance the path cursor.</summary>
public sealed class Movement(Settings settings, GroundPlanner planner, TurnCalibration calibration)
{
    private PathCursor? _path;
    private WorldPoint? _previous;
    private WorldPoint? _lastForward;
    private long _lastAt;
    private long _pulseUntil;
    private long _turnUntil;
    private long _lastProgress;
    private double _speed = settings.MoveMetersPerSecond;
    private double? _beforeTurn;
    private double? _expectedCamera;
    private int _turnsWithoutMotion;
    private int _lastTurn;
    private double? _travelHeading;
    private int _recovery;
    private long _recoveryUntil;
    private long _unorientedAt;
    private long _replanAt;
    private long _brakeUntil;
    private long _forwardSince;
    private bool _passed;
    private double _attemptDistance;
    private bool _moving;
    private long _lastAdvance;
    private WorldPoint? _anchor;

    public void Reset(bool newTarget = false, bool keepMotion = false)
    {
        _path = null;
        _passed = false;
        if (newTarget) _recovery = 0;
        _attemptDistance = 0;
        if (keepMotion) return;
        _previous = _lastForward = null;
        _pulseUntil = _turnUntil = _recoveryUntil = _unorientedAt = _lastAt = _lastProgress = _replanAt = 0;
        _beforeTurn = _travelHeading = _expectedCamera = null;
        _turnsWithoutMotion = 0;
        _speed = settings.MoveMetersPerSecond;
        _moving = false;
        _brakeUntil = 0;
        _lastAdvance = 0;
        _anchor = null;
    }

    internal double Speed => Math.Max(_speed, settings.MoveMetersPerSecond);
    internal bool Cruising(long now) => _moving && now < _pulseUntil && now >= _turnUntil &&
        now >= _brakeUntil && now >= _recoveryUntil && _unorientedAt == 0;

    public void Halt(RunContext run, bool worldVisible, bool releaseAll = false)
    {
        if (_moving || releaseAll) run.Release();
        if (_moving)
        {
            if (worldVisible)
            {
                run.Send(new(InputKind.Tap, settings.Bindings["backward"], 55));
                // The marker can turn backwards during braking. Wait for the post-brake observation.
                _brakeUntil = run.NowMs + 320;
                run.Update(run.Live with { Status = "nav.stopping", Prediction = null });
            }
            _lastForward = null;
        }
        _moving = false;
        _pulseUntil = 0;
    }

    private void NewPath(WorldPoint p, WorldPoint target, RunContext run, CancellationToken token,
        WorldPoint? obstacle = null)
    {
        var line = planner.Find(p, target, token, obstacle);
        _path = line.Length > 1 ? new PathCursor(line) : null;
        _replanAt = run.NowMs;
        run.Update(run.Live with { Rejoin = line, Prediction = null });
    }

    public DriveResult Advance(Frame frame, Scene scene, Waypoint target, WorldPoint p, bool canContinue,
        RunContext run, CancellationToken token)
    {
        long now = run.NowMs;
        var goal = target.Position;
        double distance = p.DistanceTo(goal);
        var old = _previous;
        double elapsed = Math.Clamp((frame.CapturedMs - _lastAt) / 1000d, 0, 4);
        double delta = old?.DistanceTo(p) ?? 0;
        if (scene.Flying && target.Travel == Travel.Ground)
        {
            Halt(run, false);
            run.Status("nav.airborne");
            return DriveResult.Reanchor;
        }

        if (!_moving || _anchor == null || _anchor.Value.DistanceTo(p) > 1.6)
        {
            _lastAdvance = now;
            _anchor = p;
        }
        else if (!_passed && distance > target.Radius && now - _lastAdvance > 4300)
            return Recover(p, goal, goal, target.Travel == Travel.Air, run, token);

        double maxStep = 2 + elapsed * Math.Max(_speed, settings.MoveMetersPerSecond) * 2;
        bool reached = planner.Reaches(target, p, old, maxStep);
        bool crossed = reached && target.Kind == WaypointKind.Pass;
        // Keep the measured segment for closely spaced pass points. Never carry it past a stop or bend.
        if (crossed && canContinue && old.HasValue)
        {
            run.Status("nav.passed");
            return DriveResult.Arrived;
        }
        _previous = p;
        _lastAt = frame.CapturedMs;
        _passed |= crossed;
        if (frame.CapturedMs < _brakeUntil) return DriveResult.Moving;
        if (reached || _passed)
        {
            bool needRest = _moving || (!_passed && (old == null || delta > .85));
            Halt(run, true);
            run.Status(needRest ? "nav.stopping" : "nav.arrived");
            if (needRest) return DriveResult.Moving;
            return DriveResult.Arrived;
        }
        if (now < _recoveryUntil) return DriveResult.Moving;
        if (_path == null) NewPath(p, goal, run, token);
        if (_path == null) return DriveResult.NoPath;
        double look = Math.Clamp(_speed * 1.7, 4, 22);
        var aim = _path.Aim(p, look, delta);
        if (!planner.Clear(p, aim) || (_path.Deviation > Math.Max(4, look * .6) && now - _replanAt > 450))
        {
            NewPath(p, goal, run, token);
            if (_path == null) return DriveResult.NoPath;
            aim = _path.Path[1];
            run.Status("nav.rejoin");
        }

        if (_lastForward is { } since && _moving && since.DistanceTo(p) >= 1.4)
        {
            double moved = since.DistanceTo(p);
            double sample = moved * 1000d / Math.Max(1, now - _lastProgress);
            if (sample is > .5 and < 60) _speed = .65 * _speed + .35 * sample;
            _travelHeading = Geometry.Bearing(since, p);
            _turnsWithoutMotion = 0;
            _lastForward = p;
            _lastProgress = now;
            if (distance < _attemptDistance - 2)
            {
                _recovery = 0;
                _attemptDistance = distance;
            }
        }
        if (_moving && now - _lastProgress > 2400)
            return Recover(p, aim, goal, target.Travel == Travel.Air, run, token);

        double near = Math.Max(target.Radius + _speed * 1.2, 6);
        bool precise = distance <= near || aim.DistanceTo(p) < _speed;
        if (_moving && target.Kind != WaypointKind.Pass && precise && now >= _pulseUntil)
        {
            Halt(run, true);
            return DriveResult.Moving;
        }

        if (frame.CapturedMs < _turnUntil) return DriveResult.Moving;
        if (_beforeTurn is { } prior)
        {
            double? afterTurn = scene.CameraDeg ?? (_moving ? scene.HeadingDeg : null);
            if (afterTurn is { } measuredDeg)
            {
                double observed = Geometry.Turn(prior, measuredDeg);
                bool learning = calibration.Estimate.Learned == null;
                if (calibration.Observe(_lastTurn, observed))
                {
                    _expectedCamera = measuredDeg;
                    if (learning && calibration.Estimate.Learned != null)
                        run.Log.Add("nav.yawCalibrated", $"ppd={calibration.PixelsPerDegree:F2}");
                }
            }
            _beforeTurn = null;
        }
        double? facing = scene.CameraDeg;
        // A terrain edge crossing the translucent cone may jump between two bearings on a stationary frame.
        // Carry the last commanded bearing over a weak cone. Only measured motion can correct it.
        if (_expectedCamera is { } expected)
        {
            if (facing is { } observedCamera && Math.Abs(Geometry.Turn(expected, observedCamera)) < 21)
                _expectedCamera = observedCamera;
            else
            {
                facing = expected;
                // After forward motion settles, the arrow and observed displacement must agree.
                // Do not trust the reversed arrow during a brake or the animation of a turn.
                if (_moving && now - _forwardSince > 950 && now - _turnUntil > 500 &&
                    now - _lastProgress < 420 && _travelHeading is { } travel && scene.HeadingDeg is { } arrow &&
                    Math.Abs(Geometry.Turn(arrow, travel)) < 22)
                    facing = _expectedCamera = arrow;
            }
        }
        else facing = _expectedCamera = facing ?? scene.HeadingDeg ?? _travelHeading;
        if (facing == null)
        {
            if (_unorientedAt == 0) _unorientedAt = now;
            if (now - _unorientedAt < 350) return DriveResult.Moving;
            Halt(run, true);
            run.Status("nav.heading");
            return now - _unorientedAt > 2200 ? DriveResult.Reanchor : DriveResult.Moving;
        }
        _unorientedAt = 0;
        double direction = Geometry.Bearing(p, aim);
        double yaw = Geometry.Turn(facing.Value, direction);
        bool aimed = precise && aim.DistanceTo(goal) < .01 &&
            Geometry.InCorridor(distance, yaw, target.Radius);
        if (!aimed && Math.Abs(yaw) > (precise ? 6 : 12))
        {
            if (_moving && ((precise && target.Kind != WaypointKind.Pass) || Math.Abs(yaw) > 42))
            {
                Halt(run, true);
                return DriveResult.Moving;
            }
            _lastTurn = Geometry.TurnPixels(yaw, calibration.PixelsPerDegree);
            if (++_turnsWithoutMotion > 10)
            {
                Halt(run, true);
                run.Status("nav.heading");
                return DriveResult.Reanchor;
            }
            _beforeTurn = scene.CameraDeg ?? scene.HeadingDeg;
            _expectedCamera = (facing.Value + _lastTurn / calibration.PixelsPerDegree + 360) % 360;
            run.Send(new(InputKind.Turn, Value: _lastTurn));
            _turnUntil = now + 190;
            run.Status("nav.turn");
            return DriveResult.Moving;
        }

        // Inside the approach band, let the bounded pulse run until a measured arrival or expiry.
        if (now < _pulseUntil - (precise ? 0 : 450)) return DriveResult.Moving;
        double duration = Math.Clamp((Math.Min(distance, aim.DistanceTo(p)) - target.Radius * .4) / Math.Max(.5, _speed), .5, 1.5);
        if (!_moving)
        {
            _forwardSince = _lastProgress = now;
            _lastForward = p;
            if (_attemptDistance == 0) _attemptDistance = distance;
        }
        _moving = true;
        _pulseUntil = now + (int)(duration * 1000);
        run.Send(new(InputKind.Hold, settings.Bindings["forward"], (int)(duration * 1000)));
        var prediction = Geometry.Offset(p, direction, Math.Min(duration * _speed, p.DistanceTo(aim)));
        run.Update(run.Live with { Status = "nav.forward", Prediction = [p, prediction] });
        return DriveResult.Moving;
    }

    private DriveResult Recover(WorldPoint p, WorldPoint aim, WorldPoint goal, bool flying, RunContext run, CancellationToken token)
    {
        Halt(run, false);
        _recovery++;
        _lastAdvance = run.NowMs;
        _recoveryUntil = run.NowMs + 680;
        run.Status("nav.stuck");
        if (flying && _recovery <= 2)
        {
            // A cliff can block an otherwise clear 2D route. Release auto-run, then climb in bounded steps.
            run.Send(new(InputKind.Tap, settings.Bindings["backward"], 60));
            int climb = _recovery == 1 ? 620 : 1100;
            run.Send(new(InputKind.Hold, settings.Bindings["jump"], climb));
            _recoveryUntil = run.NowMs + climb + 200;
            _path = null;
            return DriveResult.Moving;
        }
        if (_recovery == 1)
        {
            run.Send(new(InputKind.Hold, settings.Bindings["backward"], 420));
            _path = null;
            return DriveResult.Moving;
        }
        if (_recovery == 2)
        {
            var obstruction = Geometry.Offset(p, Geometry.Bearing(p, aim), 2.6);
            NewPath(p, goal, run, token, obstruction);
            if (_path != null) return DriveResult.Moving;
        }
        return _recovery <= 3 ? DriveResult.Reanchor : DriveResult.Blocked;
    }
}
