using Apap.Core;

namespace Apap.Games.AzurPromilia;

public readonly record struct AltitudeReading(double? Z, double? VerticalSpeed, double? DeltaZ = null, string? Mode = null);
public enum VerticalDirection { Up, Down }

/// <summary>Optional session-local callbacks. The frame is borrowed only during the call.</summary>
public sealed record Altimetry(
    Func<Frame, SpatialFix, double?>? MeasureStatic = null,
    Func<Frame, SpatialFix, bool, AltitudeReading>? Update = null,
    Func<int, VerticalDirection, double?>? MapSpeed = null,
    Action? Release = null)
{
    public double? VerticalSpeed(int panelSpeed, VerticalDirection direction, AltitudeMode mode = AltitudeMode.Stop)
    {
        // The original two-argument calibration has no moving-flight semantics.
        if (mode != AltitudeMode.Stop || MapSpeed == null)
            return FlightSpeed.PredictVerticalSpeed(panelSpeed, direction, mode);
        if (panelSpeed <= 0 || direction is not (VerticalDirection.Up or VerticalDirection.Down)) return null;
        return SignedSpeed(MapSpeed(panelSpeed, direction), direction);
    }

    internal static double? SignedSpeed(double? speed, VerticalDirection direction) =>
        speed is double v && double.IsFinite(v) && (direction == VerticalDirection.Up ? v > 0 : v < 0) ? v : null;
}

[Flags]
public enum SpatialFields { None = 0, Motion = 1, Terrain = 2, Altitude = 4, Panel = 8, StaticZ = 16 }

/// <summary>One writer per map and capture stream. Read never publishes trail points or starts OCR.</summary>
public sealed class SpatialTrack(Lazy<TerrainGrid?>? terrain, AtlasInfo? atlas = null, NavMeshPack? mesh = null)
{
    // The editor and relative targets use the same upper surface. Landing needs a specific layer.
    public double? TargetZ(Waypoint point) =>
        point.Vertical?.Absolute(point.Vertical.AboveGround.HasValue ? Surface(point.Position) : null);

    internal double? Surface(WorldPoint point) => terrain?.Value?.Elevation(point);
    internal double? Peak(WorldPoint a, WorldPoint b) => terrain?.Value?.Peak(a, b);
    public double DistanceMeters(WorldPoint a, WorldPoint b) => atlas?.DistanceMeters(a, b) ?? a.DistanceTo(b);

    public double[] WalkHeights(WorldPoint point) =>
        atlas != null && mesh != null ? mesh.WalkHeights(atlas, point) : [];

    internal static double? ResolveFloor(double[] levels, double? reference, double? fallback)
    {
        if (levels.Length == 0) return fallback;
        if (levels.Length == 1) return levels[0];
        if (reference is not double z) return null;
        double? match = null;
        foreach (var level in levels)
        {
            if (Math.Abs(level - z) > 2) continue;
            if (match.HasValue) return null;
            match = level;
        }
        return match;
    }

    public double? Elevation(WorldPoint point) => ResolveFloor(WalkHeights(point), null, terrain?.Value?.Elevation(point));

    internal double? LaunchGround(WorldPoint point, double? landing) =>
        ResolveFloor(WalkHeights(point), landing, landing ?? terrain?.Value?.Elevation(point))
        ?? landing ?? terrain?.Value?.Fallback(point);

    private MotionTrack? _motion;
    private long _sequence = -1, _capture;
    private SpatialFix? _last;
    private SpatialFields _computed;
    private bool _restart = true;
    internal Action? ClearPanel { get; init; }

    public SpatialFields Requested
    {
        get;
        set
        {
            // Basic fixes bypass Read, so even a short stop must break continuity here.
            var stopped = field & ~value;
            if ((stopped & SpatialFields.Motion) != 0) _motion?.Reset();
            if ((stopped & SpatialFields.Altitude) != 0) _restart = true;
            if ((stopped & SpatialFields.Panel) != 0)
            {
                ClearPanel?.Invoke();
                if (_last?.PanelSpeed != null) _last = _last with { PanelSpeed = null, PanelCapturedMs = null };
            }
            field = value;
        }
    }

    public Altimetry? Altimeter { get; private set; }

    public void Attach(Altimetry? module)
    {
        if (ReferenceEquals(module, Altimeter)) return;
        var previous = Altimeter;
        Altimeter = module;
        Reset();
        previous?.Release?.Invoke();
    }

    public void Reset()
    {
        ClearPanel?.Invoke();
        ResetMeasurements();
    }

    private void ResetMeasurements()
    {
        _last = null;
        _computed = SpatialFields.None;
        _motion?.Reset();
        _restart = true;
    }

    public SpatialFix Read(Frame frame, SpatialFix measurement, SpatialFields fields)
    {
        if (frame.CapturedMs != measurement.CapturedMs) throw new ArgumentException(nameof(measurement));
        return Read(frame.CaptureId, frame.Sequence, measurement, fields, frame);
    }

    internal SpatialFix Read(long capture, long sequence, SpatialFix measurement, SpatialFields fields, Frame? frame = null)
    {
        if (_capture != capture || _last != null && (_last.MapId != measurement.MapId ||
            measurement.CapturedMs - _last.CapturedMs is < 0 or > 1000))
            ResetMeasurements();
        if (_sequence != sequence || _last == null)
        {
            if ((_computed & SpatialFields.Motion) == 0) _motion?.Reset();
            _restart |= (_computed & SpatialFields.Altitude) == 0;
            _computed = SpatialFields.None;
            _last = measurement;
            _capture = capture;
            _sequence = sequence;
        }
        else if ((fields & SpatialFields.Panel) != 0 && _last.PanelSpeed == null && measurement.PanelSpeed != null)
            _last = _last with { PanelSpeed = measurement.PanelSpeed, PanelCapturedMs = measurement.PanelCapturedMs };
        var needed = fields & ~_computed;
        if ((needed & SpatialFields.Motion) != 0)
        {
            var m = (_motion ??= new(atlas?.UnitsPerMeter ?? 1)).Observe(_last.Position, _last.CapturedMs);
            _last = _last with { HorizontalSpeed = m.HorizontalSpeed, CourseDeg = m.Course, IsMoving = m.IsMoving };
        }
        if ((needed & SpatialFields.Terrain) != 0)
            _last = _last with { GroundZ = Elevation(_last.Position) };
        if ((needed & SpatialFields.StaticZ) != 0 && frame != null)
        {
            if ((_computed & SpatialFields.Altitude) != 0) throw new InvalidOperationException("Request static Z before dynamic altitude");
            _last = _last with { Z = Finite(Altimeter?.MeasureStatic?.Invoke(frame, _last)) };
            _restart = true;
        }
        if ((needed & SpatialFields.Altitude) != 0 && frame != null && Altimeter?.Update is { } estimate)
        {
            var altitude = estimate(frame, _last, _restart);
            _last = _last with { Z = _last.Z ?? Finite(altitude.Z), VerticalSpeed = Finite(altitude.VerticalSpeed),
                DeltaZ = Finite(altitude.DeltaZ), AltitudeMode = altitude.Mode };
            _restart = false;
        }
        _computed |= fields;
        return _last;
    }

    private static double? Finite(double? value) => value is double v && double.IsFinite(v) ? v : null;
}
