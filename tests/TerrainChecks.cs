using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void TerrainChecks()
    {
        Check(LayerGrid.Surface([new(1389, 3, 0), new(1051, 4, 0), new(1800, 1, 0)]) == 1389 &&
            LayerGrid.Surface([]) == short.MinValue, "local upper walkable surface and missing cell");
        var atlas = new AtlasInfo(Width: 100, Height: 50, MetersPerPixel: .5);
        var grid = TerrainGrid.Create(atlas, 2, 2, [246, 255, 10, 0, 30, 0, 50, 0])!;
        Check(grid.Elevation(new(0, 0)) == -1 && grid.Elevation(new(50, 25)) == 5, "signed terrain and extent");
        Check(grid.Elevation(new(25, 12.5)) == 2 && grid.Elevation(new(1.25, 0)) == -.9, "bilinear metres");
        Check(grid.Elevation(new(-1, 0)) == null && grid.Elevation(new(0, 26)) == null &&
            grid.Elevation(new(double.NaN, 0)) == null, "no ground outside grid");
        Check(TerrainGrid.Create(atlas, 2, 2, [0]) == null, "reject truncated relief");
        Check(TerrainGrid.Decode(atlas, 2, 2, "?") == null, "malformed optional relief");
        var ridge = TerrainGrid.Create(atlas, 3, 2, [0, 0, 200, 0, 0, 0, 0, 0, 200, 0, 0, 0])!;
        Check(ridge.Peak(new(0, 0), new(50, 0)) == 20 && ridge.Peak(new(30, 0), new(50, 0)) == 16 &&
            ridge.Peak(new(50, 0), new(50, 0)) == 0 && ridge.Peak(new(-1, 0), new(50, 0)) == null,
            "a relaunch samples the ridge from the actual landing, not the previous waypoint");
        var sample = new SpatialFix(atlas.Id, 0, new(0, 0), null, null, false, false,
            null, null, null, null, null, -1);
        Check(sample.HeightAboveGround == null && (sample with { Z = 2 }).HeightAboveGround == 3 &&
            (sample with { Z = 2, GroundZ = null }).HeightAboveGround == null, "unknown is not ground level");

        var felis = new AtlasInfo("felis");
        Check(Math.Abs(felis.DistanceMeters(new(0, 0), new(84, 0)) - 100) < .001 &&
            new AtlasInfo().UnitsPerMeter == 1 && atlas.UnitsPerMeter == 1, "legacy XY to scene metres");
        var felisMotion = new MotionTrack(felis.UnitsPerMeter);
        var preview = new Route("line", "line", "felis", "1", 1,
            [new(10, 10, Kind: WaypointKind.Takeoff), new(94, 10, Travel: Travel.Air)], Flight: true);
        var planned = new GroundPlanner(felis, preview).Plan(preview);
        Check(Math.Abs(planned.Distance / felis.UnitsPerMeter - 100) < .001 && planned.Legs[0].Path[^1].X == 94,
            "Felis preview length uses the same map units as the authored path");
        felisMotion.Observe(new(0, 0), 0);
        Check(Math.Abs(felisMotion.Observe(new(3.36, 0), 500).HorizontalSpeed!.Value - 8) < .001, "Felis motion in m/s");
        Check(SpatialTrack.ResolveFloor([105.4, 138.9], null, 135.7) == null &&
            SpatialTrack.ResolveFloor([235.3, 277.7], 235.132, 277) == 235.3 &&
            SpatialTrack.ResolveFloor([105.1], null, 136.1) == 105.1 &&
            SpatialTrack.ResolveFloor([], null, 136.1) == 136.1, "walkable floor selection");
        Check(FlightHeight.DepartureGoal(278.2, 295.5, 0, 289.8) == 295.5 &&
            Math.Abs(FlightHeight.DepartureGoal(278.2, 289.2, FlightHeight.HoverLift, 289.8) - 295.5) < 1e-9 &&
            FlightHeight.DepartureGoal(310, 295.5, 0, 289.8) == 310, "departure below ground");
        var terrain = new Lazy<TerrainGrid?>(() => grid);
        var track = new SpatialTrack(terrain) { Requested = SpatialFields.Motion };
        var origin = sample with { GroundZ = null, Flying = true };
        track.Read(1, 1, origin, SpatialFields.Motion);
        var east = origin with { Position = new(2, 0), CapturedMs = 250 };
        var motion = track.Read(1, 2, east, SpatialFields.Motion);
        Check(!terrain.IsValueCreated && motion.HorizontalSpeed == 8 && motion.GroundZ == null,
            "motion does not decode terrain");
        var enriched = track.Read(1, 2, east, SpatialFields.Terrain);
        Check(enriched.GroundZ == -.9 && enriched.CourseDeg == 90 &&
            ReferenceEquals(enriched, track.Read(1, 2, east, SpatialFields.Motion | SpatialFields.Terrain)),
            "additional fields reuse the same displacement and grid sample");
        var panel = east with { PanelSpeed = 1050, PanelCapturedMs = 200 };
        var complete = track.Read(1, 2, panel, SpatialFields.Panel);
        Check(complete == (enriched with { PanelSpeed = 1050, PanelCapturedMs = 200 }) &&
            ReferenceEquals(complete, track.Read(1, 2, east, SpatialFields.Panel)),
            "late panel request retains motion, terrain and the original panel timestamp");
        track.Requested = SpatialFields.None;
        track.Requested = SpatialFields.Motion;
        var after = east with { Position = new(4, 0), CapturedMs = 500 };
        Check(track.Read(1, 3, after, track.Requested).HorizontalSpeed == null,
            "stopping requests breaks motion even without an intervening extended fix");
        track.Requested |= SpatialFields.Panel;
        track.Requested &= ~SpatialFields.Panel;
        var resumed = east with { Position = new(6, 0), CapturedMs = 750 };
        Check(track.Read(1, 4, resumed, track.Requested).HorizontalSpeed == 8,
            "changing unrelated requests preserves continuous motion");
        Check(track.Read(2, 4, resumed with { CapturedMs = 1000, Position = new(8, 0) }, SpatialFields.Motion).CourseDeg == null,
            "different capture cannot inherit a motion baseline");
        Check(Altimetry.SignedSpeed(-3, VerticalDirection.Down) == -3 &&
            Altimetry.SignedSpeed(3, VerticalDirection.Up) == 3, "signed vertical metres per second");
        Check(Altimetry.SignedSpeed(3, VerticalDirection.Down) == null &&
            Altimetry.SignedSpeed(double.PositiveInfinity, VerticalDirection.Up) == null &&
            Altimetry.SignedSpeed(0, VerticalDirection.Up) == null &&
            new Altimetry().VerticalSpeed(30, VerticalDirection.Up) == null, "reject unusable vertical rates");
    }
}
