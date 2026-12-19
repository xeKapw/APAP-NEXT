using System.Text.Json;
using System.Text.Json.Nodes;
using Apap.Core;

namespace Apap.Games.AzurPromilia;

public sealed record ConvertedLine(string Name, string MapId, string Folder, bool Farm, string[] Notes,
    Route? Route = null, Route? Approach = null, string? Error = null);

public sealed record ConversionMap(AtlasInfo Atlas, Waypoint[] Origins, WorldPoint[] Nodes);

// V92 uses centered pixels and north-positive Y. NEXT stores meters from the upper left.
public static class RouteConversion
{
    private static string Text(JsonNode? value) => value?.GetValue<string>().Trim() ?? "";
    private static double Number(JsonNode? value, double fallback = 0) => value?.GetValue<double>() ?? fallback;
    private static int Integer(double n) => checked((int)Math.Round(n, MidpointRounding.AwayFromZero));
    private static JsonArray ArrayOf(JsonNode? node) => node?.AsArray() ?? [];
    private static string Map(string id) => id == "sprout_valley" ? "sprout-valley" : id;

    public static List<ConvertedLine> Read(string json, string fallbackMap, Func<string, ConversionMap> lookup,
        CancellationToken cancel = default)
    {
        var root = JsonNode.Parse(json) as JsonObject ?? throw new DataError("error.json");
        if (root["schema_version"] is { } version &&
            (version is not JsonValue value || !value.TryGetValue<int>(out int v) || v is < 1 or > 3))
            throw new DataError("convert.version");
        List<ConvertedLine> results = [];
        Dictionary<string, ConversionMap> maps = [];
        if (root["maps"] is JsonObject library)
        {
            foreach (var (map, group) in library)
                if (group is JsonObject folder && folder["routes"] is JsonObject routes)
                    foreach (var (_, route) in routes) Add(route, map);
                else Add(null, map);
        }
        else Add(root["route"] ?? root, Text(root["map_id"]));
        if (results.Count == 0) throw new DataError("convert.empty");
        return results;

        void Add(JsonNode? node, string mapId)
        {
            cancel.ThrowIfCancellationRequested();
            string name = "", folder = "";
            bool farm = false;
            HashSet<string> notes = [];
            try
            {
                var obj = node?.AsObject() ?? throw new DataError("error.json");
                name = Text(obj["name"]);
                if (name == "") name = Text(obj["id"]);
                if (name.Length > 100)
                {
                    name = name[..(char.IsHighSurrogate(name[99]) ? 99 : 100)];
                    notes.Add("convert.name");
                }
                folder = Text(obj["folder"]);
                var points = ArrayOf(obj["waypoints"]);
                if (points.Count is < 1 or > 4096) throw new DataError("route.pointCount");
                farm = obj["farm_profile"] != null || points.Any(p => Number(p?["farm_seconds"]) > 0);
                var departure = points[0]?["departure_ref"];
                foreach (string id in new[] { mapId, Text(obj["map_id"]), Text(departure?["map_id"]) })
                {
                    if (id == "") continue;
                    if (mapId != "" && Map(id) != Map(mapId)) throw new DataError("convert.mapConflict");
                    mapId = Map(id);
                }
                if (mapId == "")
                {
                    mapId = Map(fallbackMap);
                    notes.Add("convert.fallback");
                }
                if (!maps.TryGetValue(mapId, out var map)) maps[mapId] = map = lookup(mapId);
                var (route, approach) = Build(obj, name, points, farm, map, notes, cancel);
                results.Add(new(name, mapId, folder, farm, [.. notes], route, approach));
            }
            catch (Exception ex) when (ex is DataError or JsonException or InvalidOperationException or FormatException
                or OverflowException or ArgumentException or IOException or UnauthorizedAccessException)
            {
                results.Add(new(name, mapId, folder, farm, [.. notes], Error: ex is DataError e ? e.Key : "error.json"));
            }
        }
    }

    private static (Route Route, Route? Approach) Build(JsonObject obj, string name, JsonArray points, bool farm,
        ConversionMap map, HashSet<string> notes, CancellationToken cancel)
    {
        var atlas = map.Atlas;
        var profile = obj["farm_profile"]?.AsObject();
        var first = points[0]?.AsObject() ?? throw new DataError("error.json");
        if (obj["input_track"] != null || obj["macro_track"] != null || obj["recorded_vertical"] != null ||
            obj["recorded_edit"] != null || Text(obj["follow_mode"]) == "recorded_path")
            throw new DataError("convert.recorded");
        bool actions = obj["actions_version"] != null;
        if (actions && Number(obj["actions_version"]) != 1) throw new DataError("convert.version");
        bool groundStart = points.Count > 1 && points[1]?["ground_arrival"]?.GetValue<bool>() == true;
        bool flying = actions ? ArrayOf(first["actions"]).Any(a => Text(a?["kind"]) == "takeoff")
            : points.Count > 1 && !groundStart && Number(first["farm_seconds"]) == 0;
        var fences = ArrayOf(profile?["hard_fences"]).Select(f => Line(f?["points"]) ?? throw new DataError("route.geometry")).ToArray();
        var legs = new List<Waypoint>();
        Route? approach = null;
        for (int i = 0; i < points.Count; i++)
        {
            var p = points[i]?.AsObject() ?? throw new DataError("error.json");
            if (p["recording_gap_before"]?.GetValue<bool>() == true) throw new DataError("convert.recorded");
            if (ArrayOf(p["sprint_intervals"]).Count > 0) notes.Add("convert.sprint");
            bool ground = p["ground_arrival"]?.GetValue<bool>() == true;
            bool land = false;
            double seconds = Number(p["altitude_seconds"]);
            string mode = Text(p["altitude_mode"]);
            if (!actions && i > 0 && flying && ground)
            {
                if (legs.Count < 2) throw new DataError("convert.transition");
                Split();
            }
            bool takeoff = false;
            foreach (var action in ArrayOf(p["actions"]))
            {
                if (!actions || land) throw new DataError("convert.action");
                switch (Text(action?["kind"]))
                {
                    case "takeoff" when i == 0 && !takeoff:
                        takeoff = true;
                        break;
                    case "ascend" or "descend" when seconds == 0 && (i > 0 || takeoff):
                        seconds = Number(action?["seconds"]);
                        if (seconds <= 0) throw new DataError("route.flight");
                        if (Text(action?["kind"]) == "descend") seconds *= -1;
                        mode = Text(action?["mode"]);
                        break;
                    case "land" or "dismount" when i > 0 && flying:
                        land = true;
                        break;
                    default: throw new DataError("convert.action");
                }
            }
            if (mode is not ("" or "smooth" or "stop")) throw new DataError("route.flight");
            var altitude = mode == "smooth" || mode == "" && Math.Abs(seconds) is > 0 and <= 3
                ? AltitudeMode.Smooth : AltitudeMode.Stop;
            if (i > 0 && (flying && ground || !actions && !flying && !ground)) throw new DataError("convert.transition");
            if (Number(p["landing_seconds"]) != 0) notes.Add("convert.landEnd");
            bool must = p["must_reach"]?.GetValue<bool>() == true;
            var here = XY(p["x"], p["y"]);
            var station = Number(p["farm_seconds"]) > 0 ? Station(p) : null;
            bool start = i == 0;
            var kind = start && flying ? WaypointKind.Takeoff :
                must || station != null || land || i == points.Count - 1 ? WaypointKind.Stop : WaypointKind.Pass;
            var wp = new Waypoint(here.X, here.Y, kind, start && flying ? 16 : 4,
                Travel: flying && !start ? Travel.Air : Travel.Ground, Interaction: Text(p["name"]),
                AltitudeSeconds: seconds, AltitudeMode: altitude, Station: land ? null : station);
            if (start && station == null && !must)
            {
                var reference = p["departure_ref"];
                var pin = reference == null ? here : XY(reference["x"], reference["y"]);
                if (pin.DistanceTo(here) > atlas.MetersPerPixel) throw new DataError("convert.departure");
                var boss = map.Origins.FirstOrDefault(b => b.Teleport?.DistanceTo(pin) < .25);
                if (boss != null && Text(reference?["kind"]) != "teleport")
                    wp = wp with { X = boss.X, Y = boss.Y, Teleport = pin, BossName = boss.BossName, BossLocale = boss.BossLocale };
                else if (Text(reference?["kind"]) != "boss" && map.Nodes.Any(n => n.DistanceTo(pin) < .25))
                    wp = wp with { Teleport = pin };
                else notes.Add("convert.manual");
            }
            legs.Add(wp);
            if (land)
            {
                Split();
                legs[0] = legs[0] with { Station = station, Kind = station == null ? WaypointKind.Pass : WaypointKind.Stop };
            }
        }
        if (!farm && approach != null && legs.Count == 1 && legs[0].Station == null)
        {
            notes.Remove("convert.landing");
            notes.Add("convert.landEnd");
            return (approach, null);
        }
        var preset = farm && profile != null ? Options(profile, notes) : null;
        var route = new Route("", name, atlas.Id, atlas.Version, 1, [.. legs], fences, [], Flight: flying, FarmOptions: preset)
            .Checked(atlas);
        if (farm && !legs.Any(p => p.Station != null)) notes.Add("convert.noStations");
        if (fences.Length > 0)
        {
            var planner = new GroundPlanner(atlas, route);
            if (planner.Plan(route, cancel).Legs.Any(l => l.Gap) ||
                legs.Any(w => w.Station?.Sweep?.Any(p => !planner.Clear(p, p)) == true))
                throw new DataError("convert.gap");
        }
        return (route, approach);

        void Split()
        {
            notes.Add("convert.landing");
            var end = legs[^1] with { Kind = WaypointKind.Stop };
            legs[^1] = end;
            approach = new Route("", name, atlas.Id, atlas.Version, 1, [.. legs], [], [], Flight: true).Checked(atlas);
            legs.Clear();
            legs.Add(new(end.X, end.Y, WaypointKind.Pass, 4, Interaction: end.Interaction));
            flying = false;
        }

        WorldPoint XY(JsonNode? x, JsonNode? y)
        {
            if (x == null || y == null) throw new DataError("route.bounds");
            return new(Math.Round((atlas.Width / 2d + Number(x)) * atlas.MetersPerPixel, 8),
                Math.Round((atlas.Height / 2d - Number(y)) * atlas.MetersPerPixel, 8));
        }
        WorldPoint[]? Line(JsonNode? source)
        {
            var path = ArrayOf(source);
            if (path.Count == 0) return null;
            return path.Select(v => v is JsonArray { Count: 2 } pair
                ? XY(pair[0], pair[1]) : throw new DataError("route.geometry")).ToArray();
        }
        FarmStation Station(JsonObject p)
        {
            double duration = Number(p["farm_seconds"]);
            double radius = Number(p["farm_fence_radius_m"]);
            if (radius == 0) radius = Number(profile?["fence_radius_m"], 25);
            int laps = Integer(Number(p["patrol_loop_repeats"], Number(profile?["patrol_loop_repeats"], 1)));
            var sweep = Line(p["patrol_loop"]);
            if (duration != Integer(duration) || radius != Integer(radius)) notes.Add("convert.round");
            if (Number(p["farm_idle_leave_s"]) > 0 || p["farm_target"] != null || p["farm_actions"] != null ||
                Text(p["farm_mode"]) == "spot") notes.Add("convert.local");
            if (laps == 0 && sweep != null) notes.Add("convert.laps");
            string mode = Text(p["boss_zone_mode"]);
            return new(Math.Max(1, Integer(duration)), Integer(radius), 0, mode == "" ? "auto" : mode,
                Inner: Line(p["soft_fence"]), Sweep: sweep, Laps: laps == 0 ? 1 : laps,
                BossCampKills: Integer(Number(p["boss_camp_kills"], 5)), BossRespawnS: Number(p["boss_respawn_s"], 60),
                BossDailyLimit: Integer(Number(p["boss_daily_limit"], 5)));
        }
    }

    private static FarmPreset Options(JsonObject profile, HashSet<string> notes)
    {
        string[] axis = ArrayOf(profile["actions"]).Select(k => Text(k).ToLowerInvariant() switch
        {
            "lmb" => "attack", var value => value.ToUpperInvariant()
        }).ToArray();
        bool smart = profile["smart_mash"]?.GetValue<bool>() ?? axis.Length == 0;
        if (axis.Length > 0 && !BattleSequence.Valid(axis))
        {
            if (!smart) throw new DataError("convert.axis");
            axis = [];
            notes.Add("convert.axisSkipped");
        }
        int interval = Integer(Number(profile["step_interval_ms"], 300));
        int retry = Integer(Number(profile["death_retry_count"]));
        string loop = Text(profile["loop_mode"]);
        int rounds = loop == "rounds" ? Integer(Number(profile["loop_value"], 1)) : 1;
        if (loop is not ("" or "once" or "rounds") || rounds is < 1 or > 999) notes.Add("convert.rounds");
        if (interval is < 180 or > 5000 || retry is < 0 or > 2) notes.Add("convert.limits");
        if (profile["smart_mash_combo"] != null || profile["target_species"] != null ||
            profile["scan_switch_enabled"] != null || profile["ranged_pull_char"] != null) notes.Add("convert.advanced");
        return new(smart, axis.Length == 0 ? null : axis, Math.Clamp(interval, 180, 5000),
            Math.Clamp(retry, 0, 2), rounds is >= 1 and <= 999 ? rounds : 1);
    }
}
