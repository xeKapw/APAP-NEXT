using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void ConvertRoutes()
    {
        static ConversionMap Map(string id) => new(new(id, "3", 800, 600, .25),
            [new(110, 100, Teleport: new(100, 75), BossName: "A", BossLocale: "zh-CN")], [new(102, 70)]);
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
    }
}
