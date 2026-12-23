using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Plugins.DailyChests;

public sealed partial class ChestHandoffController
{
    private (double? Ground, double? Obstacle, double Distance) CalibrateStanding()
    {
        _landed = true;
        double dist = _position.DistanceTo(Chest.ToWorld2D());
        var grid = _game.NavMesh;
        if (grid == null)
        {
            _z = _options.BakedStandingZ?.Invoke(_spec.ChestId) ?? Chest.Z;
            return (null, null, dist);
        }
        double? ground = grid.TryGroundHeight(_atlas, _position, out float g) == true ? g : null;
        double? obstacle = grid.TryObstacleHeight(_atlas, _position, out float o) == true ? o : null;
        if (_segment.TouchdownResetsByWaypointIndex != null &&
            (ground is not { } z || !double.IsFinite(z) || Math.Abs(z - Chest.Z) > _options.SurfaceToleranceMeters))
        {
            _z = Chest.Z;
            return (ground, obstacle, dist);
        }
        _z = ChestFlightMath.ResolveStandingZ(ground, obstacle, Chest.Z, dist, _options);
        return (ground, obstacle, dist);
    }

    private double? EffectiveFlightSpeed(long nowMs) => _game.EffectiveFlightSpeed(nowMs);

    private bool Adjust(RunContext run, double goal)
    {
        double delta = goal - _z;
        if (!double.IsFinite(delta) || Math.Abs(delta) <= _options.AltitudeToleranceMeters) return false;
        long now = run.NowMs;
        var (ms, meters) = _game.StationaryAdjustment(now, delta, _options.MaxVerticalHoldMs);
        if (ms <= 0) return false;
        ClearWait();
        string binding = delta > 0 ? "jump" : "descend";
        double before = _z;
        Key(run, binding, ms, 0);
        _z += meters;
        if (_stage == HandoffStage.RecoverFlight)
        {
            run.Log.Add("dailyChests.recover",
                $"{_spec.ChestId} adjust z={before:F1}->{_z:F1} goal={goal:F1} key={binding} ms={ms}");
        }
        return true;
    }

    private HandoffStepResult Key(RunContext run, string binding, int duration, int settle)
    {
        var kind = binding == "interact" || binding == "jump" && duration == _options.TapMs
            ? InputKind.Tap : InputKind.Hold;
        run.Send(new(kind, _game.Settings.Bindings[binding], duration));
        _ready = run.NowMs + duration + settle;
        return Pending;
    }

    private HandoffStepResult Turn(RunContext run, double yaw, int? settleMs = null)
    {
        int pixels = Geometry.TurnPixels(yaw, _turn.PixelsPerDegree);
        _course.Turn(pixels, _turn.PixelsPerDegree);
        run.Send(new(InputKind.Turn, Value: pixels));
        _ready = run.NowMs + (settleMs ?? _options.TurnSettleMs);
        return Pending;
    }

    private ChestOutcome Review(string reason, long now) =>
        new(ChestOutcomeStatus.Review, _landed ? RecoveryHint.OffMountDrifted : RecoveryHint.NearPointMounted,
            reason, ElapsedSeconds: (now - _start) / 1000.0);

    private HandoffStepResult Exit(RunContext run, ChestOutcome outcome)
    {
        _outcome = outcome;
        if (_spec.ExitPolicy == ChestExitPolicy.SegmentEndTeleport) return Finish(run, false);
        run.Release();
        ClearWait();
        _stage = HandoffStage.RecoverFlight;
        _dashing = false;
        _recoverAt = _ready = run.NowMs;
        return Pending;
    }

    private HandoffStepResult Recover(Frame frame, Scene scene, RunContext run, CancellationToken cancel)
    {
        long now = run.NowMs;
        if (scene.Flying)
        {
            if (_flyingSince == 0) _flyingSince = frame.CapturedMs;
            if (frame.CapturedMs - _flyingSince < _options.FlightConfirmMs) return Pending;
            if (_jump > 0)
            {
                _game.ConfirmLaunch(_launchAt);
                _jump = 0;
            }
            if (Adjust(run, _returnZ)) return Pending;
            Locate(frame, scene, run, cancel);
            return Finish(run, true);
        }
        _flyingSince = 0;
        if (_jump == 3)
        {
            if (now - _launchAt < _options.LaunchTimeoutMs) return Pending;
            if (_attempts > _options.LaunchRetries) return Finish(run, false);
            _jump = 0;
            ClearWait();
            return Key(run, _attempts == 1 ? "backward" : "right", _options.EscapeMs, _options.LandingSettleMs);
        }
        if (_jump == 0)
        {
            if (!Locate(frame, scene, run, cancel)) return Pending;
            var (rawG, rawO, dist) = CalibrateStanding();
            cancel.ThrowIfCancellationRequested();
            _launchAt = run.NowMs;
            _attempts++;
            string gText = rawG is { } gv ? $"{gv:F1}" : "n/a";
            string oText = rawO is { } ov ? $"{ov:F1}" : "n/a";
            run.Log.Add("dailyChests.recover",
                $"{_spec.ChestId} takeoff try={_attempts} standZ={_z:F1} chestZ={Chest.Z:F1} returnZ={_returnZ:F1} rawG={gText} rawO={oText} dist={dist:F1}m");
        }
        ClearWait();
        _jump++;
        if (_jump < 3) return Key(run, "jump", _options.TapMs, _options.JumpIntervalMs - _options.TapMs);
        _z += _options.LaunchLiftMeters;
        return Key(run, "jump", _options.JumpHoldMs, 0);
    }

    private void ClearWait()
    {
        _waitSince = 0;
        _waitReason = "";
    }

    private void LogWait(RunContext run, long now, string reason, Scene scene, ChestPerceptionSnapshot? snap)
    {
        if (_waitReason != reason)
        {
            _waitReason = reason;
            _waitSince = now;
            return;
        }
        if (now - _waitSince < _options.WaitLogIntervalMs || now - _lastWaitLog < _options.WaitLogIntervalMs) return;
        _lastWaitLog = now;
        string cam = scene.CameraDeg is { } c ? $"{c:F0}" : "null";
        string mnt = snap?.MountHudVisible is { } m ? m.ToString() : "null";
        double dist = _position.DistanceTo(Chest.ToWorld2D());
        run.Log.Add("dailyChests.wait",
            $"{_spec.ChestId} stage={_stage} reason={reason} wait={(now - _waitSince) / 1000.0:F1}s fly={scene.Flying} cam={cam} mnt={mnt} dist={dist:F1}m");
    }

    private HandoffStepResult Finish(RunContext run, bool flying)
    {
        run.Release();
        _stage = HandoffStage.Complete;
        return new(true, _stage, _outcome, flying, !flying && _spec.ExitPolicy == ChestExitPolicy.InPlaceTakeoff);
    }
}
