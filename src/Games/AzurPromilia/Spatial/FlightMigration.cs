using Apap.Core;

namespace Apap.Games.AzurPromilia;

// At the file boundary only. The source has already passed the legacy schema checks.
internal static class FlightMigration
{
    public static Route Upgrade(Route route, AtlasInfo atlas, TerrainGrid? terrain)
    {
        if (!route.Flight || route.SpatialVersion != null || route.PreviewOnly) return route;
        if (route.MapVersion != atlas.Version || route.MapId != atlas.Id) throw new DataError("route.version");
        if (route.Purpose == RoutePurpose.Patrol)
        {
            var actions = route.Points.Select(p => p with { Altitude = null }).ToArray();
            return (route with { Points = actions, SpatialVersion = 1, FlightReference = FlightSpeed.ReferencePanel }).Checked(atlas);
        }
        if (terrain == null) throw new DataError("route.flightTerrain");
        double Ground(WorldPoint point) => terrain.Elevation(point) ?? throw new DataError("route.flightTerrain");
        var points = route.Points;
        var heights = points.Select(p => Math.Max(Ground(p.Position), p.Altitude ?? double.MinValue) + 6).ToArray();
        var converted = points.Select((p, i) => p with
        {
            Altitude = null, AltitudeSeconds = 0, AltitudeMode = AltitudeMode.Stop,
            Vertical = new(1, Z: Math.Round(heights[i], 2)), Radius = i > 0 ? 6.5 : p.Radius
        }).ToArray();
        return (route with { Points = converted, SpatialVersion = 1 }).Checked(atlas);
    }
}
