using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

public sealed partial class GroundTravel
{
    private readonly FlightTerrain? _pinTerrain;
    private FlightPin? _pin;
    private bool _pinNeeded, _pinTried, _pinRetained;

    private double? DepartureFloor(WorldPoint here, Waypoint target) =>
        _departureFloor = _game.LaunchGround(here, _position.Teleported ? target : null);

    private void ResetHeight()
    {
        _launchGround = null;
        _height?.Reset();
    }

    private void LogHeight(RunContext run, string reason)
    {
        if (_height == null) return;
        var h = _height.Read(run.NowMs);
        run.Log.Add("nav.flightHeight", $"point={_index + 1} event={reason} mode={h.Mode} z={h.Z:F2} delta={h.DeltaZ:F2} speed={_game.Speed.Effective(run.NowMs):F0}");
    }

    private void CancelPin()
    {
        _pinRetained |= _pin?.Outstanding == true;
        _pin = null;
        _pinNeeded = false;
    }

    private double? _escapeZ;

    private void PrepareBypass(Scene scene, RunContext run)
    {
        _movement.FlightZ = _movingUntil == 0 && !_vertical.Pending && _movement.LastClimb == null
            ? ReferenceZ(run.NowMs) : null;
        _movement.AllowClimb = _movement.FlightZ.HasValue && _pinTerrain != null && _game.Pin != null &&
            _route.Purpose == RoutePurpose.Patrol && _game.Settings.CalibrateFlight && !_pinRetained && !scene.InCombat;
    }

    private Arrival? RecoverEscape(WorldPoint here, Waypoint target, Scene scene, RunContext run, bool force = false)
    {
        if (_movement.LastClimb is not { } obstacle || _movement.Recovering) return null;
        if (!_game.Foreground || scene.InCombat) return Arrival.Approaching;
        var terrain = _pinTerrain!;
        var z = ReferenceZ(run.NowMs);
        if (!force && here.DistanceTo(target.Position) > target.Radius + _movement.Speed && z is double height &&
            terrain.SeekingPad(obstacle, here, height)) return null;
        _movement.Halt(run, true, releaseAll: true);
        _movement.Reset();
        if (z == null || _pinRetained || _game.Pin == null || !scene.Flying)
            return EscapeReview(run);
        _escapeZ = z;
        run.Log.Add("nav.flightRemeasure", $"point={_index+1} target={z:F1}");
        _pin = new(_game, terrain, here, z, run.NowMs, _game.Pin);
        return Arrival.Approaching;
    }

    private Arrival EscapeReview(RunContext run)
    {
        _movement.Halt(run, true, releaseAll: true);
        run.Update(run.Live with { Status = "nav.returnManual", RejoinHeight = _escapeZ });
        return Arrival.Review;
    }

    private bool TryPin(WorldPoint here, Scene scene, RunContext run)
    {
        if (!_pinNeeded || _pinTried || _pinRetained || !scene.Flying || scene.InCombat ||
            _movingUntil != 0 || !_game.Foreground || _game.Locator == null ||
            _game.Pin == null || _pinTerrain == null || _pinTerrain.Landing(_pinTerrain.CellAt(here)) == null)
            return false;
        _pinTried = true;
        _movement.Halt(run, true, releaseAll: true);
        _pin = new(_game, _pinTerrain, here, _plannedZ, run.NowMs, _game.Pin, waitForClear: true);
        return true;
    }

    private async ValueTask<Arrival> ReadPin(Frame frame, Scene scene, RunContext run, CancellationToken token)
    {
        var pin = _pin!;
        if (!scene.InCombat && !await pin.Advance(frame, scene, run, token).ConfigureAwait(false))
            return Arrival.Approaching;
        CancelPin();
        if (pin.Outstanding) run.Log.Add("nav.pinRetained", pin.Progress);
        if (_escapeZ is double target)
        {
            if (pin.Outstanding || pin.Measured is not double measured || !scene.Flying || scene.InCombat ||
                scene.Page != "ap.world" || !_game.Foreground || !_game.IsCurrent(frame)) return EscapeReview(run);
            double hold = Altitude.Hold(_game.Speed, target - measured, run.NowMs, _game.Hud.Sprinting);
            if (!double.IsFinite(hold) || Math.Abs(hold) > 15 ||
                hold != 0 && !_pinTerrain!.CanAdjust(pin.Player, measured, target)) return EscapeReview(run);
            _movement.LastClimb = null;
            _height?.Launch(measured, 0);
            _plannedZ = target;
            _checkedLeg = false;
            _movingLimit = null;
            if (hold != 0) _vertical.StartDistance(new(hold, target - measured,
                _game.Hud.Sprinting ? null : _game.Speed.MeasuredRate(AltitudeMode.Stop, run.NowMs)));
            run.Log.Add("nav.correctZ", $"Z={measured:F1} -> {target:F1} hold={hold:F2}s");
            return Arrival.Approaching;
        }
        if (pin.Outstanding) return Arrival.Approaching;
        if (pin.Measured is double z && scene is { Flying: true, InCombat: false, Page: "ap.world" } &&
                 _game.Foreground && _game.IsCurrent(frame) && _height != null)
        {
            _height.Launch(z, 0);
            _plannedZ = z;
            _checkedLeg = false;
            _movingLimit = null;
            LogHeight(run, "pin");
        }
        else run.Log.Add("nav.pinMiss", pin.Progress);
        return Arrival.Approaching;
    }
}
