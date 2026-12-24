using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Plugins.DailyChests;

// Model estimates only. No telemetry is used to select a hold or confirm arrival.
internal static class ChestHeight
{
    internal static double? Finite(double? value) => value is { } v && double.IsFinite(v) ? v : null;
    internal static string Text(double? value) => Finite(value)?.ToString("F3") ?? "n/a";

    internal static string SpeedLog(double? panel, string source) =>
        $"panel={Text(panel)} speedSource={source} referenceSpeed={FlightSpeed.ReferencePanel}";

    internal static string HorizontalSpeedLog(double? panel) =>
        SpeedLog(panel, panel is > 300 and < 2500 ? "estimate" : "reference");

    internal static void Plan(RunContext run, string stage, double? target) =>
        run.Update(run.Live with { Height = Finite(target) is { } z
            ? new HeightObservation("chest", run.NowMs, TargetZ: z, Stage: stage, KeepTarget: true) : null });

    internal static void Action(RunContext run, string stage, long at, int ms, double? target,
        double? start, double delta, double? panel, ChestPlannerOptions? flight,
        string key, string? chestId = null, bool locationLost = false)
    {
        double? end = Finite(start + delta);
        string source = flight == null ? "fixedLift" : panel is >= 300 and <= 2500 ? "estimate" : "reference";
        if (!locationLost)
            run.Update(run.Live with { Height = new("chest", at, Z: null, TargetZ: Finite(target),
                DeltaZ: Finite(delta), EffectivePanel: Finite(panel), Stage: stage,
                ActionStartZ: Finite(start), ActionEndZ: end, ActionMs: ms, KeepTarget: true, SpeedSource: source) });
        string speed = flight == null ? $"speedSource={source}" :
            $"{SpeedLog(panel, source)} scale={FlightSpeed.Scale(panel):F3} upMps={flight.AscendMetersPerSecond} downMps={flight.DescendMetersPerSecond} " +
            $"deadUpSec={flight.AscendDeadSeconds} deadDownSec={flight.DescendDeadSeconds}";
        run.Log.Add(stage == "recoverAdjust" ? "dailyChests.recover" : "dailyChests.height",
            $"chest={chestId ?? "n/a"} stage={stage} key={key} startZ={Text(start)} expectedEndZ={Text(end)} " +
            $"targetZ={Text(target)} dz={delta:F3} remaining={Text(target - end)} ms={ms} locationLost={locationLost} {speed}");
    }

    internal static void Clear(RunContext run, string reason)
    {
        if (run.Live.Height is not { Model: "chest" } last) return;
        run.Update(run.Live with { Height = null });
        run.Log.Add("dailyChests.height", $"invalid reason={reason} stage={last.Stage} lastZ={Text(last.Z)}");
    }
}

public sealed partial class DailyChestsActivity
{
    private double? _transitZ;
    private bool _afterCaveReset;
    private int _heightContinuity = -1;

    // Display only. Begin still resolves its own arrival independently of traversal history.
    private double? NextTransitZ(PlannedChestSegment segment)
    {
        if (_handoff is not ChestHandoffController controller) return null;
        if (_waypointIndex == 0) return controller.PlannedArrivalZ(segment, 0);
        double? previous = _transitZ;
        if (segment.TouchdownResetsByWaypointIndex?.TryGetValue(_waypointIndex - 1, out var reset) == true)
        {
            previous = reset.PostResetAltitudeMeters;
            _afterCaveReset = true;
        }
        if (previous is not { } z) return null;
        z = ChestFlightMath.AfterHold(z, segment.Route.Points[_waypointIndex].AltitudeSeconds, _flightOptions);
        // CaveTouchdownResetSpec.ArrivalZ uses only holds after the most recent reset.
        if (!_afterCaveReset && segment.CheckpointsByWaypointIndex.TryGetValue(_waypointIndex, out var cp) &&
            cp.ViewpointAltitudeAboveChestMeters < 0) z = Math.Max(z, cp.ChestPosition.Z);
        return z;
    }

    private void CheckHeightContinuity(RunContext run)
    {
        if (_heightContinuity == _game.Discontinuity) return;
        ChestHeight.Clear(run, _heightContinuity < 0 ? "reset" : "discontinuity");
        _heightContinuity = _game.Discontinuity;
    }

    private void ObserveHandoff(RunContext run, ChestCheckpointSpec checkpoint)
    {
        ChestHeight.Clear(run, "handoff_begin");
        if (_handoff is ChestHandoffController controller) controller.ObserveHandoff(run);
        else run.Log.Add("dailyChests.handoff", checkpoint.ChestId);
    }
}

public sealed partial class ChestHandoffController
{
    private bool _heightLocationLost;
    private (string Stage, double Target)? _heightPlan;

    private void ObservePlan(RunContext run, string stage, double? target)
    {
        _heightPlan = ChestHeight.Finite(target) is { } z ? (stage, z) : null;
        if (!_heightLocationLost) ChestHeight.Plan(run, stage, target);
    }

    private void ObserveAction(RunContext run, string stage, long at, int ms, double target,
        double start, double delta, double? panel, string key, bool fixedLift = false)
    {
        _heightPlan = (stage, target);
        ChestHeight.Action(run, stage, at, ms, target, start, delta, panel,
            fixedLift ? null : _options.Flight, key, _spec.ChestId, _heightLocationLost);
    }

    internal double? PlannedArrivalZ(PlannedChestSegment segment, int index)
    {
        if (CaveTouchdownResetSpec.ArrivalZ(segment, index, _options.Flight) is { } resetZ) return resetZ;
        var points = segment.Route.Points;
        double? origin = _options.TakeoffGroundZ?.Invoke(segment);
        if (!origin.HasValue && _game.NavMesh?.TryGroundHeight(_atlas, points[0].Position, out float ground) == true)
            origin = ground;
        return origin is { } z && double.IsFinite(z)
            ? ChestFlightMath.ArrivalZ(z, points.AsSpan(0, index + 1), _options,
                segment.DepartureLaunchLiftMeters, segment.CheckpointsByWaypointIndex)
            : null;
    }

    internal void ObserveHandoff(RunContext run)
    {
        double offset = _spec.ViewpointAltitudeAboveChestMeters;
        bool walk = _segment.WalkApproach != null;
        ObservePlan(run, walk ? "walkChain" : "handoff", TargetZ);
        run.Log.Add("dailyChests.handoff",
            $"{_spec.ChestId} chestZ={Chest.Z:F3} offset={offset:+0.000;-0.000;0.000} requestedZ={Chest.Z + offset:F3} targetZ={TargetZ:F3} plannedArrivalZ={ChestHeight.Text(_z)} returnZ={ChestHeight.Text(_returnZ)}{(walk ? " walkChain" : "")}");
    }

    private void ObserveRecoveryTarget(RunContext run, string stage) => ObservePlan(run, stage, _returnZ);

    private void ObserveHeight(RunContext run, string stage, double? target, double? ground = null)
    {
        _heightPlan = ChestHeight.Finite(target) is { } z ? (stage, z) : null;
        if (_heightLocationLost) return;
        if (!double.IsFinite(_z))
        {
            ChestHeight.Clear(run, "missing_altitude");
            return;
        }
        run.Update(run.Live with { Height = new("chest", run.NowMs, _z, ChestHeight.Finite(target),
            ChestHeight.Finite(ground), Stage: stage, KeepTarget: true) });
    }
}
