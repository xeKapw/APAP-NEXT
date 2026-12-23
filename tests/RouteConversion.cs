using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void ConvertRoutes()
    {
        static ConversionMap Map(string id) => new(new(id, "3", 800, 600, .25),
            [new(110, 100, Teleport: new(100, 75), BossName: "A", BossLocale: "zh-CN")], [new(102, 70)]);
        var generated = RouteConversion.Read("""
            {"name":"ring","actions_version":1,"farm_profile":{},"waypoints":[
             {"x":8,"y":20},{"x":20,"y":20,"ground_arrival":true,"farm_seconds":20,"farm_fence_radius_m":15}]}
            """, "felis", Map, mixed: true).Single();
        Check(generated.Route?.Points[1].Station is { ClosedSweep:true, Sweep.Length:8 } &&
            generated.Notes.Contains("convert.autoRing"), "generate a soft-boundary patrol ring");
        var ringPlan = new GroundPlanner(Map("felis").Atlas, generated.Route!).Plan(generated.Route!);
        Check(ringPlan.Legs.Length == 1 && ringPlan.Circuits is {Length:10} && ringPlan.Circuits.All(l => !l.Gap),
            "ring preview keeps main leg indexing and includes return");
        var wrapped = RouteConversion.Read("""
            {"schema_version":1,"map_id":"sprout_valley","route":{"name":"flight","waypoints":[
              {"x":8,"y":20,"altitude_seconds":2.5},{"x":100,"y":-40,"altitude_seconds":-4,"must_reach":true},
              {"x":120,"y":60}]}}
            """, "felis", Map).Single().Route!;
        Check(wrapped is { Flight: true, MapId: "sprout-valley", MapVersion: "3" } &&
            wrapped.Points[0] is { Kind: WaypointKind.Takeoff, Teleport: { X: 102, Y: 70 }, AltitudeMode: AltitudeMode.Smooth }
            && wrapped.Points[1] is { X: 125, Y: 85, AltitudeSeconds: -4, Kind: WaypointKind.Stop, AltitudeMode: AltitudeMode.Stop },
            "centered coordinates, old vertical fields, mandatory stop and TP");
        var batch = RouteConversion.Read("""
            {"maps":{"felis":{"routes":{
              "bad":{"name":"broken","waypoints":[{"x":0}]},
              "camp":{"name":"camp","actions_version":1,
                "farm_profile":{"actions":["lmb","q","3"],"loop_mode":"rounds","loop_value":2,"step_interval_ms":140,
                  "hard_fences":[{"points":[[200,200],[220,200],[220,250]]}]},
                "waypoints":[{"x":0,"y":0,"departure_ref":{"kind":"boss","map_id":"felis","x":0,"y":0}},
                  {"x":60,"y":0,"ground_arrival":true,"farm_seconds":40,"boss_zone_mode":"boss",
                    "boss_camp_kills":3,"boss_respawn_s":75,"boss_daily_limit":0,"farm_fence_radius_m":20,
                    "soft_fence":[[20,-40],[100,-40],[100,40],[20,40]],"patrol_loop":[[40,0],[60,20]],"patrol_loop_repeats":2}]},
              "macro":{"name":"macro","input_track":{},"waypoints":[{"x":10,"y":6}]}
            }}}}
            """, "sprout-valley", Map);
        Check(batch.Count == 3 && batch[0].Error == "route.bounds" && batch[2].Error == "convert.recorded",
            "malformed and recorded rows do not erase a valid sibling");
        var transit = RouteConversion.Read("""
            {"name":"entry","actions_version":1,"farm_profile":{},"waypoints":[
             {"x":8,"y":20,"farm_seconds":15},{"x":18,"y":20,"must_reach":true},
             {"x":20,"y":20,"farm_seconds":20},{"x":21,"y":20}]}
            """, "felis", Map).Single();
        Check(transit.Route?.Points is [{ Station: null, Teleport: not null }, { Station: null },
            { Station.Seconds: 20 }, { Station: null }], "ordinary conversion also excludes v92's TP and plain stops");
        var farm = batch[1].Route ?? throw new InvalidOperationException(batch[1].Error);
        Check(batch[1].Farm && !farm.Flight && farm.Points[0] is { BossName: "A", X: 110, Y: 100, Teleport: { X: 100, Y: 75 } }
            && farm.HealingPin(null) == null, "boss pin, ground arrival and healing are distinct");
        Check(farm.Points[1].Station is { Mode: "boss", BossCampKills: 3, BossRespawnS: 75, BossDailyLimit: 0,
                Inner.Length: 4, Outer: null, Laps: 2, Sweep.Length: 2, Hard: 0, Soft: 20, Seconds: 40 }
            && farm.Fences![0][0] == new WorldPoint(150,25), "exclude polygons differ from station bounds");
        Check(farm.FarmOptions is { Smart: false, Delay: 180, Rounds: 2, Axis: ["attack","Q","3"] },
            "manual combat sequence preserves order and legal intervals");
        var split = RouteConversion.Read("""
            {"name":"mixed","actions_version":1,"waypoints":[
                {"x":8,"y":20,"actions":[{"kind":"takeoff"},{"kind":"ascend","seconds":5}]},
                {"x":18,"y":30,"actions":[{"kind":"descend","seconds":1.5,"mode":"stop"},{"kind":"land"}]},
                {"x":24,"y":34,"ground_arrival":true,"farm_seconds":30,"boss_zone_mode":"normal"}]}
            """, "felis", Map).Single();
        Check(split is { Farm: true, Route.Flight: false, Approach.Flight: true } && split.Notes.Contains("convert.landing")
            && split.Approach.Points[^1] is { AltitudeSeconds: -1.5, AltitudeMode: AltitudeMode.Stop }
            && split.Approach.Points[^1].Position == split.Route.Points[0].Position &&
            split.Route.Points[0] is { Teleport: null, AltitudeSeconds: 0 } && split.Route.Points[1].Station?.Mode == "normal",
            "preserve the manual hand-off at the flight destination");
        var unsupported = RouteConversion.Read("""
            {"name":"mount","actions_version":1,"waypoints":[{"x":8,"y":20,"actions":[{"kind":"mount"}]}]}
            """, "felis", Map).Single();
        Check(unsupported is { Error: "convert.action", Route: null }, "unhandled actions are not silently discarded");
        const string missing = """
            {"name":"cliff","actions_version":1,"waypoints":[{"x":0,"y":0},
              {"x":60,"y":0,"actions":[{"kind":"descend","seconds":2,"mode":"smooth"}]},
              {"x":120,"y":0,"actions":[{"kind":"ascend","seconds":14,"mode":"stop"}]}]}
            """;
        var mixedFlight = RouteConversion.Read("""
            {"name":"camp","actions_version":1,"waypoints":[{"x":0,"y":0},
              {"x":60,"y":0,"actions":[{"kind":"descend","seconds":2,"mode":"smooth"}]},
              {"x":120,"y":0,"farm_seconds":20}]}
            """, "felis", Map, mixed: true).Single();
        Check(mixedFlight is { Issue: null, Route.Purpose: RoutePurpose.Mixed } &&
            mixedFlight.Route.Points[0].Actions is [{ Kind: "takeoff" }] &&
            mixedFlight.Route.Points[1] is { Travel: Travel.Air, Actions: [{ Kind: "descend" }] },
            "inferred takeoff survives mixed farm conversion with an airborne departure");
        Check(RouteConversion.Read(missing.Replace("\"x\":120", "\"farm_seconds\":20,\"x\":120"),
            "felis", Map, mixed: true).Single().Issue == "route.mixedHeight",
            "an ascent after the final ground fight needs a takeoff");
        var map = Map("felis") with { Origins = [] };
        var terrain = TerrainGrid.Create(map.Atlas, 2, 2, new byte[8]);
        var inferred = RouteConversion.Read(missing, "felis", _ => map with { Terrain = terrain }).Single();
        Check(inferred is { Issue: "route.flightOrigin", Choices.Length: 1, Route.Flight: true } &&
            inferred.Notes.Contains("convert.inferred") && inferred.Route.Points[0].Teleport == null &&
            inferred.Choices[0].Start.Teleport == map.Nodes[0] && inferred.Route.Points[2].AltitudeSeconds == 14,
            "infer missing departure but never silently substitute a nearby pin");
        var noTerrain = RouteConversion.Read(missing, "felis", _ => map).Single();
        Check(noTerrain is { Issue: "route.flightOrigin", Choices.Length: 1 } &&
            noTerrain.Choices[0].Start.Teleport == map.Nodes[0], "timed flight offers a pin without a terrain grid");
        var fromBoss = RouteConversion.Read(missing, "felis", Map).Single();
        Check(fromBoss is { Issue: null, Choices: null, Route.Flight: true } &&
            FlightMigration.Upgrade(fromBoss.Route, map.Atlas, null) is { FlightReference: 900 } timed &&
            timed.Points[0].BossName == "A" && timed.Points[2].AltitudeSeconds == 14 &&
            timed.PreviewReason(() => (map.Atlas.Version, null)) == null,
            "a recognized boss departure keeps 900-speed actions without a terrain grid");
        Check(RouteConversion.Read(missing, "felis", _ => map with { Terrain = terrain, Nodes = [new(100, 75)] })
            .Single() is { Issue: null, Route.Flight: true, Choices: null }, "inferred flight passes real migration with an exact pin");
        Check(RouteConversion.Read(missing.Replace("\"x\":60", "\"ground_arrival\":true,\"x\":60"), "felis", Map)
            .Single() is { Route: null, Error: "route.flight" }, "ground arrivals contradict an inferred flight");
    }
}
