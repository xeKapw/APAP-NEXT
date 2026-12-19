using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

public enum Arrival { Approaching, Confirmed, Skip, Unavailable }

/// <summary>One destination at a time. A transport request never advances the waypoint itself.</summary>
public sealed class GroundTravel
{
    private readonly GameSession _game;
    private readonly Positioning _position;
    private readonly Movement _movement;
    private readonly GroundPlanner _planner;
    private readonly Route _route;
    private int _index;
    private readonly Waypoint[] _anchors;
    private readonly HashSet<WorldPoint> _used = [];
    private Waypoint? _target;
    private int _continuity;
    private long _noPromptAt;
    private long _lastInteract;
    private long _launchedAt;
    private bool _departureHandled;
    private long? _atOriginSince;
    private bool _reviewing;
    private readonly PatrolRotation _rotation;
    private long _missingFlightAt;
    private readonly VerticalMotion _vertical = new();
    private bool _finishAfterVertical;
    private bool _arrived;
    private bool _lastPoint;
    private int _interactions;
    private int _reanchors;
    private double _best;
    private bool _wasControlling;
    private bool _atDestination;
    private bool _canContinue;
    private bool _localStop;
    private bool _nudged;
    private long _nextNudge;

    public GroundTravel(GameSession game, AtlasInfo atlas, Route route)
    {
        _game = game;
        _rotation = new(game.Settings.SwitchParty, game.Settings.SwitchSeconds, game.Settings.PartyKeys);
        _position = new Positioning(game);
        _route = route;
        _planner = new GroundPlanner(atlas, route, game.NavMesh);
        _movement = new Movement(game.Settings, _planner, game.Calibration);
        _anchors = route.Points.Where(p => p.Teleport.HasValue).DistinctBy(p => p.Teleport).ToArray();
    }

    public void Target(int index, WorldPoint? lastMeasured, bool continuous, bool lastPoint, Waypoint? localStop = null)
    {
        _index = index;
        _nudged = false;
        _localStop = localStop != null;
        var point = localStop ?? _route.Points[index];
        _target = point;
        _lastPoint = lastPoint;
        _arrived = _finishAfterVertical = false;
        _used.Clear();
        _reanchors = 0;
        _best = double.PositiveInfinity;
        bool carry = continuous && _canContinue && _wasControlling;
        _canContinue = localStop == null && _route.CanContinueMoving(index);
        _movement.Reset(newTarget: true, keepMotion: carry);
        _interactions = 0;
        _atOriginSince = null;
        _reviewing = false;
        _launchedAt = _missingFlightAt = 0;
        _departureHandled = false;
        _lastInteract = _noPromptAt = 0;
        _atDestination = false;
        _wasControlling = carry;
        if (!continuous || point.Teleport != null)
        {
            _game.Scanner?.Reset();
            _position.Reset(point.Teleport, lastMeasured, point);
        }
        if (point.Teleport is { } a) _used.Add(a);
        _continuity = _game.Discontinuity;
    }

    public void Reobserve()
    {
        _game.Scanner?.Reset();
        _movement.Reset();
        _position.Reset(_wasControlling ? null : _target?.Teleport, departure: _target);
        _reviewing = false;
        _atOriginSince = null;
        _missingFlightAt = 0;
        _vertical.Interrupt();
        _lastInteract = _noPromptAt = 0;
        _wasControlling = _atDestination = false;
        _continuity = _game.Discontinuity;
    }

    public async ValueTask<Arrival> AdvanceAsync(Frame? frame, RunContext run, CancellationToken token)
    {
        var target = _target!;
        var scene = await _game.ObserveAsync(frame, run, token, position: _position,
            lookForInteraction: _atDestination && target.Kind == WaypointKind.Interact)
            .ConfigureAwait(false);
        if (_game.Discontinuity != _continuity)
        {
            // Never replay movement samples or a half-completed interaction after combat or capture loss.
            if (_wasControlling) Reobserve();
            _continuity = _game.Discontinuity;
        }
        if (scene == null || frame == null || (!scene.Flying && !_rotation.FlightGrace(frame.CapturedMs)) || scene.Page != "ap.world")
            _vertical.Interrupt();
        if (_game.BlockedReason is { } blocked)
        {
            run.Fail(blocked);
            return Arrival.Unavailable;
        }
        if (scene == null || frame == null) return Arrival.Approaching;
        if (_route.Flight && !_rotation.LightEffect(frame.CapturedMs))
            _game.Hud.Observe(frame, scene, run, token, _movement.Cruising(run.NowMs) && !_reviewing);

        if (_lastInteract != 0 && _atDestination && scene.Page == "ap.world" &&
            !scene.Hits.ContainsKey("interact") && run.NowMs - _lastInteract < 4500)
        {
            run.Status("nav.interacted");
            return Arrival.Confirmed;
        }
        if (scene.Page != "ap.world" && _wasControlling)
        {
            _movement.Halt(run, false);
            Reobserve();
        }
        var state = _position.Observe(frame, scene, run, token, _rotation.MapGrace(run.NowMs));
        if (!_game.IsCurrent(frame)) return Arrival.Approaching;
        if (state == LocationState.Unavailable) return Recovery(run, "nav.locationFailed");
        if (state == LocationState.Observing)
        {
            if (!_rotation.FlightGrace(run.NowMs))
                _vertical.Interrupt();
            // Relocation owns the map round trip. Its transition frames must not reset the
            // search seed and retry count through Reobserve on the next discontinuity.
            if (_position.InMap) _wasControlling = false;
            if (_position.InMap || (_position.Failures >= 2 && !_rotation.FlightGrace(run.NowMs)))
            {
                if (_reviewing) _game.Scanner?.Reset();
                _reviewing = false;
                _movement.Halt(run, scene.Page == "ap.world");
                if (!_position.InMap && !_arrived && !_finishAfterVertical && !_localStop &&
                    _position.RecoveryPoint is { } measured)
                    TryNudge(scene, run, target, measured);
            }
            return Arrival.Approaching;
        }
        _wasControlling = true;
        var here = _position.Position;
        if (!_arrived && !_finishAfterVertical && !_rotation.LightEffect(frame.CapturedMs) &&
            _game.Scanner?.Scan(frame, scene, here, run) == true)
        {
            // Brake once. Releasing again on each frame could cut the reverse tap short.
            if (!_reviewing)
            {
                _vertical.Interrupt();
                _movement.Halt(run, true, releaseAll: true);
                _reviewing = true;
            }
            run.Status("discovery.review");
            return Arrival.Approaching;
        }
        if (_reviewing)
        {
            _reviewing = false;
            _movement.Reset();
        }
        double remaining = here.DistanceTo(target.Position);
        if ((_vertical.Pending || target.Travel == Travel.Air || _arrived && target.Kind == WaypointKind.Takeoff)
            && !scene.Flying && !_rotation.FlightGrace(frame.CapturedMs))
        {
            _movement.Halt(run, true);
            if (_missingFlightAt == 0) _missingFlightAt = run.NowMs;
            run.Status("nav.checkFlight");
            return run.NowMs - _missingFlightAt < 1800 ? Arrival.Approaching : Skip(run, "nav.flightLost");
        }
        _missingFlightAt = 0;
        if (_vertical.Pending)
        {
            int ms = _vertical.Pulse(run.NowMs);
            if (ms > 0)
            {
                run.Send(new(InputKind.Hold, _game.Settings.Bindings[_vertical.Ascending ? "jump" : "descend"], ms));
                run.Status(_vertical.Ascending ? "nav.ascend" : "nav.descend");
                if (_arrived || _finishAfterVertical) return Arrival.Approaching;
            }
        }
        if (_finishAfterVertical) return Arrival.Confirmed;
        if (_arrived) return FinishFlight(target, run);

        if (target.Kind == WaypointKind.Takeoff)
        {
            if (remaining > target.Radius)
            {
                return Skip(run, "nav.originFar");
            }
            if (scene.Flying)
            {
                run.Status("nav.flying");
                bool compensate = !_departureHandled && _launchedAt == 0 && _position.Teleported && _index == 0;
                if (!_departureHandled && _launchedAt != 0) _game.Speed.Launch(_launchedAt);
                _departureHandled = true;
                if (compensate && (target.AltitudeMode == AltitudeMode.Smooth || target.AltitudeSeconds < 0))
                {
                    // Establish the ground-launch height at rest before starting a moving segment.
                    _movement.Halt(run, true);
                    _arrived = true;
                    StartVertical(0, AltitudeMode.Stop, run, 3);
                    return Arrival.Approaching;
                }
                return FinishFlight(target, run, compensate ? 3 : 0);
            }
            if (_launchedAt != 0)
                return run.NowMs - _launchedAt < 3500 ? Arrival.Approaching : Skip(run, "nav.launchFailed");
            _atOriginSince ??= run.NowMs;
            // The mounted and flight indicators can lag the first world frame after teleportation.
            long stable = run.NowMs - _atOriginSince.Value;
            if (stable < 450 || scene.Mounted && stable < 1800)
            {
                run.Status("nav.checkFlight");
                return Arrival.Approaching;
            }
            if (scene.Mounted) return Skip(run, "nav.stillMounted");
            run.Status("nav.takeoff");
            _launchedAt = run.NowMs;
            for (int press = 0; press < 3; press++)
            {
                if (press != 0) await Task.Delay(180, token).ConfigureAwait(false);
                if (!_game.IsCurrent(frame) || !_game.Foreground) return Arrival.Approaching;
                _game.Key(run, scene, "jump", 650);
            }
            return Arrival.Approaching;
        }
        if (remaining + 2 < _best)
        {
            if (double.IsFinite(_best)) _reanchors = 0;
            _best = remaining;
        }
        var result = _movement.Advance(frame, scene, target, here, _canContinue, run, token);
        if (result == DriveResult.Moving && _game.Foreground && _game.IsCurrent(frame))
            _rotation.Tick(run, scene, target, remaining, _movement.Speed, _movement.Cruising(run.NowMs), _vertical.Pending);
        switch (result)
        {
            case DriveResult.Arrived:
                _atDestination = true;
                if (target.Travel == Travel.Air) return FinishFlight(target, run);
                if (target.Kind != WaypointKind.Interact) return Arrival.Confirmed;
                return Interact(scene, run);
            case DriveResult.NoPath:
                return Recovery(run, "nav.gap", target.Travel == Travel.Air);
            case DriveResult.Blocked:
            case DriveResult.Reanchor:
                return Recovery(run, "nav.reanchor", target.Travel == Travel.Air);
            default:
                _atDestination = false;
                return Arrival.Approaching;
        }
    }

    // Only a recent measured map marker may authorize this probe. It never advances a waypoint.
    private void TryNudge(Scene scene, RunContext run, Waypoint target, WorldPoint measured)
    {
        if (_nudged || run.NowMs < _nextNudge || !_game.Foreground || target.Travel != Travel.Air ||
            scene.CameraDeg is not { } camera || scene.HeadingDeg is not { } heading) return;
        double bearing = Geometry.Bearing(measured, target.Position);
        double clearance = Math.Max(12, _movement.Speed * 1.5);
        if (measured.DistanceTo(target.Position) <= target.Radius + clearance ||
            Math.Abs(Geometry.Turn(camera, bearing)) > 12 || Math.Abs(Geometry.Turn(heading, bearing)) > 12 ||
            !_planner.Clear(measured, Geometry.Offset(measured, camera, clearance))) return;
        _nudged = true;
        _nextNudge = run.NowMs + 15000;
        _game.Act(run, scene, new(InputKind.Hold, _game.Settings.Bindings["forward"], 400), 600);
        run.Status("nav.nudge");
        run.Log.Add("nav.nudge", $"point={_index + 1} heading={heading:F1} camera={camera:F1}");
    }

    private void StartVertical(double seconds, AltitudeMode mode, RunContext run, double extra)
    {
        long at = run.NowMs;
        double hold = _game.Speed.Duration(seconds, mode, at, extra);
        _vertical.Start(hold);
        run.Log.Add("nav.flightHold", $"point={_index + 1} mode={mode} speed={_game.Speed.Effective(at):F0} ref={seconds:F3}s hold={hold:F3}s extra={extra:F1}m");
    }

    private Arrival FinishFlight(Waypoint point, RunContext run, double extra = 0)
    {
        // A previous smooth action may outlast a short segment. Never overlap opposite inputs.
        if (_vertical.Pending)
        {
            if (point.AltitudeSeconds == 0 && !_lastPoint && point.Kind == WaypointKind.Pass)
                return Arrival.Confirmed;
            _movement.Halt(run, true);
            _arrived = true;
            return Arrival.Approaching;
        }
        if (point.AltitudeSeconds == 0 && extra == 0) return Arrival.Confirmed;
        StartVertical(point.AltitudeSeconds, point.AltitudeMode, run, extra);
        if (point.AltitudeMode == AltitudeMode.Smooth && !_lastPoint) return Arrival.Confirmed;
        _movement.Halt(run, true);
        _finishAfterVertical = true;
        return Arrival.Approaching;
    }

    private Arrival Interact(Scene scene, RunContext run)
    {
        if (_lastInteract > 0 && run.NowMs - _lastInteract < 1600) return Arrival.Approaching;
        if (scene.Hits.ContainsKey("interact") && _interactions < 3)
        {
            _game.Key(run, scene, "interact", 350);
            _lastInteract = run.NowMs;
            _interactions++;
            run.Status("nav.interacting");
            return Arrival.Approaching;
        }
        _noPromptAt = _noPromptAt == 0 ? run.NowMs : _noPromptAt;
        if (run.NowMs - _noPromptAt < 3000) return Arrival.Approaching;
        return Skip(run, "nav.noInteraction");
    }

    private Arrival Skip(RunContext run, string reason)
    {
        run.Fail(reason);
        return _route.Flight ? Arrival.Unavailable : Arrival.Skip;
    }

    private Arrival Recovery(RunContext run, string reason, bool flying = false)
    {
        _movement.Halt(run, flying || reason == "nav.gap", releaseAll: true);
        string failure = reason == "nav.reanchor" ? "nav.stalled" : reason;
        if (_target is { Travel: Travel.Air })
        {
            // Movement has already tried local avoidance. Re-register here without teleporting to the start.
            if (_reanchors == 0)
            {
                _reanchors++;
                Reobserve();
                run.Status("nav.relocate");
                return Arrival.Approaching;
            }
            if (flying && !_vertical.Pending && _planner.CanRejoinFlight(_route, _index, _position.Position))
            {
                _movement.Reset();
                run.Fail(failure);
                return Arrival.Skip;
            }
            return Skip(run, failure);
        }
        if (_target is { Kind: WaypointKind.Takeoff } || _reanchors >= 2) return Skip(run, failure);
        run.Log.Add(reason);
        _reanchors++;
        var nearest = _localStop ? null : _anchors.Where(p => !_used.Contains(p.Teleport!.Value))
            .MinBy(p => p.Teleport!.Value.DistanceTo(_target!.Position));
        if (nearest?.Teleport is { } anchor) _used.Add(anchor);
        _position.Reset(nearest?.Teleport, departure: nearest);
        _movement.Reset();
        _wasControlling = false;
        return Arrival.Approaching;
    }
}
