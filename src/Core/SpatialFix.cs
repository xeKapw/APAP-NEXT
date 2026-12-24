namespace Apap.Core;

/// <summary>Read-only telemetry in metres and m/s. EffectivePanel uses HUD units; AtMs is monotonic.</summary>
public sealed record HeightObservation(string Model, long AtMs, double? Z = null, double? TargetZ = null,
    double? GroundZ = null, double? DeltaZ = null, double? VerticalSpeed = null, double? EffectivePanel = null,
    string? Stage = null, double? MeasuredZ = null, long CaptureId = 0, long MeasuredMs = 0,
    double? ActionStartZ = null, double? ActionEndZ = null, int ActionMs = 0, bool KeepTarget = false,
    string? SpeedSource = null)
{
    public double? Agl => Z - GroundZ;
    public double? Remaining => TargetZ - Z;

    public bool Current(long capture, long now, long since) => CaptureId != 0 && CaptureId == capture &&
        AtMs > since && now - AtMs is >= 0 and <= 1000;

    // A persistent waypoint is not a fresh observation. Never renew the estimate to keep its goal visible.
    public HeightObservation? At(long capture, long now, long since)
    {
        if (CaptureId == 0 || CaptureId != capture) return null;
        bool measured = MeasuredZ != null && MeasuredMs > since && now - MeasuredMs is >= 0 and <= 1000;
        bool samePhase = AtMs > since && now >= AtMs;
        bool active = ActionMs > 0 ? samePhase && now - AtMs < ActionMs : Current(capture, now, since);
        if (active) return measured || MeasuredZ == null ? this : this with { MeasuredZ = null, MeasuredMs = 0 };
        var goal = samePhase && KeepTarget ? TargetZ : null;
        if (goal == null && !measured) return null;
        return new(Model, AtMs, TargetZ: goal, Stage: goal != null ? Stage : null,
            MeasuredZ: measured ? MeasuredZ : null, CaptureId: capture, MeasuredMs: measured ? MeasuredMs : 0,
            KeepTarget: goal != null);
    }

    public static HeightObservation FromFix(SpatialFix fix, double? panel) =>
        new(fix.AltitudeMode ?? "flight", fix.CapturedMs, fix.Z, GroundZ: fix.GroundZ,
            DeltaZ: fix.DeltaZ, VerticalSpeed: fix.VerticalSpeed, EffectivePanel: panel,
            SpeedSource: panel != null ? "estimate" : null);
}

/// <summary>One accepted map measurement. Monotonic milliseconds, metres, m/s and clockwise
/// degrees from north. PanelSpeed stays in HUD units and has its own capture time.</summary>
public sealed record SpatialFix(string MapId, long CapturedMs, WorldPoint Position,
    double? HeadingDeg, double? CameraDeg, bool Mounted, bool Flying,
    double? HorizontalSpeed = null, double? CourseDeg = null, bool? IsMoving = null,
    int? PanelSpeed = null, long? PanelCapturedMs = null, double? GroundZ = null,
    double? Z = null, double? VerticalSpeed = null, double? DeltaZ = null, string? AltitudeMode = null)
{
    public double? HeightAboveGround => Z - GroundZ;
}
