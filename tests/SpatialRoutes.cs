using System.Text.Json;
using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void SpatialRoutes(Waypoint origin, Waypoint air)
    {
        var atlas = new AtlasInfo();
        var absolute = air with { Vertical = new(2, Z: 0) };
        var relative = air with { X = 5, Vertical = new(3, AboveGround: 10) };
        var route = new Route("xyz", "xyz", atlas.Id, atlas.Version, 1,
            [origin, absolute, relative], Flight: true, SpatialVersion: 1);
        Route RoundTrip(Route r) => JsonSerializer.Deserialize<Route>(
            JsonSerializer.Serialize(r, JsonFile.Options), JsonFile.Options)!.Checked(atlas);
        var saved = RoundTrip(route);
        var takeoff = origin with { Teleport = origin.Position };
        Check(saved.PreviewReason() == "route.flightOrigin", "XYZ without a teleport remains preview only");
        var grid = TerrainGrid.Create(atlas, 2, 2, new byte[8]);
        Check(!saved.HasFlightTerrain(null) && saved.HasFlightTerrain(grid) &&
            !(saved with { Points = [takeoff, relative with { X = -1 }] }).HasFlightTerrain(grid),
            "XYZ needs terrain and a sample for each relative target");
        var original = RoundTrip(route with { Purpose = RoutePurpose.FarmShiny, Points = [takeoff,
            absolute with { Kind = WaypointKind.Stop }, relative with { Kind = WaypointKind.Pass }] });
        var converted = RoundTrip(MixedRoute.Upgrade(original));
        Check(converted.Id == original.Id && converted.Revision == original.Revision &&
            converted.Purpose == RoutePurpose.Mixed && converted.Points[1].Station?.Combat == "s" &&
            converted.Points[2].Station == null && converted.Points[2].Vertical == relative.Vertical &&
            converted.PreviewReason(() => (atlas.Version, grid)) == null &&
            converted.PreviewReason(() => (atlas.Version, null)) == "route.flightTerrain" &&
            MixedRoute.Commands(converted, 0).Select(c => c.Action.Kind).SequenceEqual(["ground", "takeoff"]) &&
            MixedRoute.Commands(converted, 1).Select(c => c.Action.Kind).SequenceEqual(["air", "s", "ground", "takeoff"]),
            "convert S once, preserve altitude, land at a station and resume flight");
        var calibration = absolute with { CalibrateGround = true };
        foreach (var purpose in new[] { RoutePurpose.Patrol, RoutePurpose.FarmShiny })
        {
            var anchored = RoundTrip(route with { Purpose = purpose, Points = [takeoff, absolute, relative] });
            Check(anchored.PreviewOnly && anchored.PreviewReason(() => (atlas.Version, grid)) == null &&
                anchored.PreviewReason(() => (atlas.Version, null)) == "route.flightTerrain" &&
                anchored.PreviewReason(() => ("other", grid)) == "route.version" &&
                RoutePurpose.Accepts(anchored, purpose) && !RoutePurpose.Accepts(anchored, "farm"),
                "only the intended XYZ controller runs an anchored line");
            var marked = RoundTrip(anchored with { Points = [takeoff, calibration, relative] });
            Check(marked.PreviewReason() == "route.flightCalibration", "touchdown blocks anchored lines");
            Check(marked.PreviewOnly && marked.Points[1].CalibrateGround && marked.Points[1].Vertical == absolute.Vertical &&
                marked.Points[2] == saved.Points[2], "touchdown preserves arrival height and the following air leg");
        }
        var configured = RoundTrip(route with { Defaults = new(30, 5, 4),
            Points = [origin, absolute with { DwellSeconds = 2.5 }] });
        Check(configured.Defaults == new FlightDefaults(30, 5, 4) && configured.Points[1].DwellSeconds == 2.5 &&
            configured.Points[1].Vertical == absolute.Vertical, "new-point defaults do not rewrite existing targets");
        var shiny = RoundTrip(route with { Purpose = RoutePurpose.FarmShiny });
        Check(shiny.Points.SequenceEqual(saved.Points) && shiny.PreviewOnly &&
            shiny.CombatStop(shiny.Points[1]) && !saved.CombatStop(saved.Points[1]) &&
            !shiny.CombatStop(origin) && !shiny.CombatStop(air with { Kind = WaypointKind.Pass }),
            "patrol and shiny share coordinates; only shiny stops are combat points");
        Check(saved.PreviewOnly && saved.Points[1].Vertical?.Absolute(null) == 0,
            "XYZ cannot enter a timed controller; absolute zero needs no grid");
        var target = saved.Points[2].Vertical!;
        Check(target.Absolute(null) == null && target.Absolute(-5) == 5 && target.Tolerance == 3,
            "relative target requires terrain, preserving tolerance");
        var legacy = RoundTrip(route with { SpatialVersion = null, Points = [origin, air with { AltitudeSeconds = -2, Altitude = 100 }] });
        Check(legacy.PreviewReason() == "route.spatialVersion" && (legacy with { PreviewOnly = true }).PreviewReason() == "route.previewOnly",
            "unconverted flight cannot reach a controller");
        var timed = legacy with { Points = [takeoff with { AltitudeSeconds = 2.06 },
            air with { AltitudeSeconds = -1.19, AltitudeMode = AltitudeMode.Smooth }, air with { X = 3 }] };
        var migrated = FlightMigration.Upgrade(timed, atlas, grid);
        Check(migrated.SpatialVersion == 1 && migrated.PreviewReason(() => (atlas.Version, grid)) == null &&
            migrated.FlightReference == 900 && migrated.Points.SequenceEqual(timed.Points) &&
            RoundTrip(migrated).Points.SequenceEqual(timed.Points) && RoundTrip(migrated).FlightReference == 900,
            "timed patrol keeps 900-speed holds and departure modes across saves without terrain lifting");
        var pinned = migrated with { Points = [migrated.Points[0] with { HoldTarget = new(1, Z: 175) },
            migrated.Points[1] with { HoldTarget = new(1, AboveGround: 15) }, migrated.Points[2]] };
        Check(RoundTrip(pinned).Points.SequenceEqual(pinned.Points), "fixed heights retain timed actions and movement modes");
        var measuredLine = migrated with { Points = [
            migrated.Points[0] with { HoldMeters = 8.74, AltitudeSeconds = 1.34 },
            pinned.Points[1] with { AutoHold = true }, air with { HoldMeters = 0 }
        ] };
        Check(RoundTrip(measuredLine).Points.SequenceEqual(measuredLine.Points) &&
            !JsonSerializer.Serialize(migrated, JsonFile.Options).Contains("autoHold"),
            "save manual meters, generated height and explicit zero without changing legacy points");
        var oldShiny = legacy with { Purpose = RoutePurpose.FarmShiny };
        var batch = FlightMigration.Upgrade(oldShiny, atlas, grid);
        Check(batch.Points[1] is { Radius: 6.5, Vertical.Z: 106, Altitude: null } &&
            batch.PreviewReason() == "route.flightOrigin" && oldShiny.Points[1].Altitude == 100,
            "shiny migration preserves the source, uses recorded elevation and never invents a teleport");
        Check(FlightMigration.Upgrade(migrated, atlas, null) == migrated &&
            FlightMigration.Upgrade(legacy with { PreviewOnly = true }, atlas, grid).PreviewReason() == "route.previewOnly",
            "migration cannot be reapplied or promote a blocked file");
        Check(!JsonSerializer.Serialize(legacy, JsonFile.Options).Contains("calibrateGround") &&
            JsonSerializer.Serialize(calibration, JsonFile.Options).Contains("\"calibrateGround\""),
            "only marked stops add the calibration key");
        foreach (var invalid in new[] {
            legacy with { Points = [origin, air with { CalibrateGround = true }] },
            route with { Points = [calibration, relative] },
            route with { Points = [origin, calibration with { Travel = Travel.Ground }] },
            route with { Points = [origin, calibration with { Kind = WaypointKind.Pass }] } })
        {
            bool rejected = false;
            try { invalid.Checked(atlas, editing: true); }
            catch (DataError e) when (e.Key == "route.calibrateGround") { rejected = true; }
            Check(rejected, "even drafts restrict calibration to non-origin XYZ air stops");
        }
        Check(!legacy.PreviewOnly && legacy.Points[1] is { AltitudeSeconds: -2, Altitude: 100, Vertical: null },
            "legacy time and recorded height retain independent meanings");
        var longHold = air with { AltitudeSeconds = -65, HoldMeters = FlightSpeed.ReferenceMeters(-65, AltitudeMode.Stop), AltitudeMode = AltitudeMode.Stop };
        Check(RoundTrip(migrated with { Points = [takeoff, longHold] }).Points[1].AltitudeSeconds == -65,
            "long signed meter commands survive validation and serialization");
        foreach (var invalid in new Route[] {
            migrated with { Points = [takeoff, air with { HoldMeters = 1, HoldTarget = new(1, Z: 10) }] },
            migrated with { Points = [takeoff, air with { HoldMeters = 10, AltitudeSeconds = -1 }] },
            migrated with { Points = [takeoff, air with { AutoHold = true }] },
            migrated with { Points = [takeoff, pinned.Points[1]] },
            route with { Points = [origin, relative with { HoldMeters = 0 }] },
            migrated with { FlightReference = 800 }, migrated with { Points = [takeoff, absolute] },
            migrated with { Points = [takeoff, air with { AltitudeSeconds = FlightSpeed.MaxReferenceSeconds + 1 }] },
            configured with { Purpose = RoutePurpose.FarmShiny }, route with { Defaults = new(30, 0, 4) },
            route with { Points = [origin, relative with { Kind = WaypointKind.Pass, DwellSeconds = 5 }] },
            route with { Points = [origin, relative with { DwellSeconds = 601 }] },
            route with { SpatialVersion = 2 }, route with { SpatialVersion = null },
            route with { Points = [origin] }, route with { Points = [origin, air] },
            route with { Points = [origin, calibration with { Vertical = null }] },
            route with { Points = [origin, absolute with { AltitudeSeconds = 1 }] },
            route with { Points = [origin, relative with { Altitude = 20 }] },
            route with { Points = [origin, air with { Vertical = new(1, 10, 20) }] },
            route with { Points = [origin, air with { Vertical = new(0, 10) }] },
            route with { Points = [origin, air with { Vertical = new(1, AboveGround: -1) }] },
            route with { Points = [origin, air with { Vertical = new(1, double.NaN) }] } })
        {
            bool rejected = false;
            try { invalid.Checked(atlas); }
            catch (DataError e) when (e.Key is "route.verticalTarget" or "route.spatialVersion" or "route.dwell" or "route.flight") { rejected = true; }
            Check(rejected, "reject incomplete, mixed or unsupported spatial schema");
        }
    }
}
