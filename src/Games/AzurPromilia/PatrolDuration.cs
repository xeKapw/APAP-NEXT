using Apap.Core;

namespace Apap.Games.AzurPromilia;

public sealed record PatrolDuration(long DurationMs, int Samples)
{
    public static string Key(Route route) =>
        (route.SpatialVersion != null && route.FlightReference == null ? "precise:" : "standard:") + route.ContentKey();

    public static PatrolDuration For(Route route, ILookup<string, long> history,
        double walkingSpeed, double panel, TerrainGrid? terrain)
    {
        var recent = history[Key(route)].Take(5).ToArray();
        if (recent.Length > 0) return new((long)Math.Round(recent.Average()), recent.Length);

        double scale = panel / FlightSpeed.ReferencePanel;
        double flightSpeed = (route.MapId == "felis" ? 6.7 : 7.6) * scale;
        var first = route.Points[0];
        double seconds = first.Teleport != null ? 16 : route.Flight ? 2 : 0;
        double? height = terrain?.Elevation(first.Position) + FlightHeight.GroundRise;
        double outgoing = 0;
        for (int index = 0; index < route.Points.Length; index++)
        {
            var point = route.Points[index];
            double travel = index == 0 ? 0 : route.Points[index - 1].Position.DistanceTo(point.Position) /
                (point.Travel == Travel.Air ? flightSpeed : walkingSpeed);
            if (route.FlightReference != null)
            {
                // Timed actions belong to the departure point. A smooth hold overlaps the next leg.
                seconds += Math.Max(travel, outgoing) + (point.DwellSeconds ?? 0);
                int reference = Altitude.ReferenceIndex(point, index);
                double? floor = point.HoldTarget?.AboveGround != null && reference < route.Points.Length
                    ? terrain?.Elevation(route.Points[reference].Position) : null;
                double? targetDelta = Altitude.Adjustment(point, height, floor);
                double meters = targetDelta ?? FlightSpeed.ReferenceMeters(point.AltitudeSeconds, point.AltitudeMode);
                bool moving = point.AltitudeMode == AltitudeMode.Smooth && index + 1 < route.Points.Length;
                bool timed = !targetDelta.HasValue && (moving || point.AltitudeMode == AltitudeMode.Stop);
                double signed = timed ? FlightSpeed.TimedSeconds(point.AltitudeSeconds, point.AltitudeMode, scale) :
                    FlightSpeed.ReferenceSeconds(meters / scale, moving ? AltitudeMode.Smooth : AltitudeMode.Stop);
                height += timed ? FlightSpeed.ReferenceMeters(signed, point.AltitudeMode) * scale : meters;
                double hold = Math.Abs(signed);
                outgoing = moving ? hold : 0;
                if (!moving) seconds += hold;
                continue;
            }
            double vertical = 0;
            bool stationary = index == 0 || point.StationaryAltitude;
            if (route.SpatialVersion != null && point.Vertical is { } target)
            {
                var next = target.Absolute(terrain?.Elevation(point.Position));
                if (next - height is double delta)
                {
                    double distance = Math.Max(0, Math.Abs(delta) - target.Tolerance);
                    vertical = Math.Abs(FlightSpeed.ReferenceSeconds(Math.CopySign(distance / scale, delta),
                        stationary ? AltitudeMode.Stop : AltitudeMode.Smooth));
                }
                height = next;
            }
            seconds += (stationary ? travel + vertical : Math.Max(travel, vertical)) + (point.DwellSeconds ?? 0);
        }
        if (route.Loop) seconds += route.Points[^1].Position.DistanceTo(first.Position) / walkingSpeed;
        return new(Math.Max(1000, (long)Math.Round(seconds * 1000)), 0);
    }
}
