using System.Text.Json;
using System.Text.Json.Nodes;
using Apap.Core;

namespace Apap.Games.AzurPromilia;

public sealed record ConvertedLine(string Name, string MapId, string Folder, bool Farm, string[] Notes,
    Route? Route = null, Route? Approach = null, string? Error = null,
    string? Issue = null, OriginChoice[]? Choices = null);

public sealed record OriginChoice(string Label, double Distance, Waypoint Start);
public sealed record ConversionMap(AtlasInfo Atlas, Waypoint[] Origins, WorldPoint[] Nodes,
    TerrainGrid? Terrain = null, string[]? Labels = null, NavMeshPack? NavMesh = null);

// V92 uses centered pixels and north-positive Y. NEXT stores meters from the upper left.
public static class RouteConversion
{
    private static string Text(JsonNode? value) => value?.GetValue<string>().Trim() ?? "";
    private static double Number(JsonNode? value, double fallback = 0) => value?.GetValue<double>() ?? fallback;
    private static int Integer(double n) => checked((int)Math.Round(n, MidpointRounding.AwayFromZero));
    private static JsonArray ArrayOf(JsonNode? node) => node?.AsArray() ?? [];
    private static string Map(string id) => id == "sprout_valley" ? "sprout-valley" : id;

    // A local file from the standalone editor can contain closed rings before it has a
    // mixed purpose. Upgrade in memory, keeping the original revision for the next save.
    internal static Route ReadLocal(Stream stream)
    {
        using var doc = JsonDocument.Parse(stream, new() { MaxDepth = JsonFile.Options.MaxDepth });
        return ReadLocal(doc.RootElement);
    }

    public static Route ReadLocal(JsonElement root)
    {
        var source = root.Deserialize<Route>(JsonFile.Options) ?? throw new DataError("route.invalid");
        if (!root.TryGetProperty("routePlugin", out var owner) || owner.ValueKind != JsonValueKind.String ||
            !owner.ValueEquals("farm")) return source;
        if (root.TryGetProperty("waypoints", out _)) throw new DataError("convert.version");
        return MixedRoute.FromFarm(source, "farm") with { Id = source.Id, Revision = source.Revision };
    }

    public static List<ConvertedLine> Read(string json, string fallbackMap, Func<string, ConversionMap> lookup,
        CancellationToken cancel = default, bool mixed = false)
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
                if (mixed && obj["points"] is JsonArray)
                {
                    farm = true;
                    mapId = Text(obj["mapId"]);
                    if (obj["waypoints"] != null)
                        throw new DataError("convert.version");
                    var original = obj.Deserialize<Route>(JsonFile.Options) ?? throw new DataError("route.invalid");
                    if (original.Points == null || original.Points.Any(p => p == null))
                        throw new DataError("route.pointCount");
                    var target = lookup(mapId).Atlas;
                    string? owner = obj["routePlugin"]?.GetValue<string>();
                    if (owner == null) original = original.Checked(target);
                    var draft = MixedRoute.FromFarm(original, owner).Checked(target);
                    var problem = draft.PreviewReason();
                    results.Add(new(name, mapId, folder, true, problem != null ? [problem] : [], draft, Issue: problem));
                    return;
                }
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
                var (route, approach) = Build(obj, name, points, farm, map, notes, cancel, mixed && farm);
                var initial = approach ?? route;
                string? issue = mixed && farm ? route.PreviewReason() : Inspect(initial, map);
                if (mixed && farm && issue != null) notes.Add(issue);
                var choices = issue is "route.flightOrigin" or "convert.startHere" && notes.Contains("convert.manual")
                    ? Choices(initial, map, cancel) : null;
                results.Add(new(name, mapId, folder, farm, [.. notes], route, approach, Issue: issue, Choices: choices));
            }
            catch (Exception ex) when (ex is DataError or JsonException or InvalidOperationException or FormatException
                or OverflowException or ArgumentException or IOException or UnauthorizedAccessException)
            {
                results.Add(new(name, mapId, folder, farm, [.. notes], Error: ex is DataError e ? e.Key : "error.json"));
            }
        }
    }

    // Keep timed points until save: a different start changes the entire height profile.
    private static string? Inspect(Route route, ConversionMap map)
    {
        if (!route.Flight) return route.Points[0].Teleport == null ? "convert.startHere" : null;
        try
        {
            var spatial = FlightMigration.Upgrade(route, map.Atlas, map.Terrain);
            return spatial.PreviewReason(() => (map.Atlas.Version, map.Terrain));
        }
        catch (DataError error) { return error.Key; }
    }

    private static OriginChoice[] Choices(Route route, ConversionMap map, CancellationToken cancel)
    {
        var first = route.Points[0];
        var nearby = map.Nodes.Select((pin, i) => new OriginChoice(map.Labels?[i] ?? "", pin.DistanceTo(first.Position),
            first with { X = pin.X, Y = pin.Y, Teleport = pin, Interaction = map.Labels?[i] ?? "" }))
            .Where(c => c.Distance <= 250).OrderBy(c => c.Distance).Take(3);
        List<OriginChoice> valid = [];
        foreach (var choice in nearby)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                var candidate = (route with { Points = [choice.Start, .. route.Points.Skip(1)] }).Checked(map.Atlas);
                if (Inspect(candidate, map) != null) continue;
                if (candidate.Fences is { Length: > 0 } && new GroundPlanner(map.Atlas, candidate, map.NavMesh)
                    .Plan(candidate, cancel).Legs.Any(l => l.Gap)) continue;
                valid.Add(choice);
            }
            catch (DataError) { /* A bad alternative must not invalidate the original. */ }
        }
        return [.. valid];
    }

    private static (Route Route, Route? Approach) Build(JsonObject obj, string name, JsonArray points, bool farm,
        ConversionMap map, HashSet<string> notes, CancellationToken cancel, bool mixed)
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
        bool inferred = actions && !flying && points.Count > 1 && !groundStart && Number(first["farm_seconds"]) == 0 &&
            !points.Any(p => ArrayOf(p?["actions"]).Any(a => Text(a?["kind"]) == "takeoff")) &&
            points.TakeWhile(p => p?["ground_arrival"]?.GetValue<bool>() != true)
                .Any(p => ArrayOf(p?["actions"]).Any(a => Text(a?["kind"]) is "ascend" or "descend"));
        if (inferred)
        {
            flying = true;
            notes.Add("convert.inferred");
        }
        var fences = ArrayOf(profile?["hard_fences"]).Select(f => Line(f?["points"]) ?? throw new DataError("route.geometry")).ToArray();
        var explicitZones = new HashSet<FarmStation>(ReferenceEqualityComparer.Instance);
        var legs = new List<Waypoint>();
        if (mixed)
        {
            for (int i = 0; i < points.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                var p = points[i]?.AsObject() ?? throw new DataError("error.json");
                if (p["recording_gap_before"]?.GetValue<bool>() == true) throw new DataError("convert.recorded");
                if (ArrayOf(p["sprint_intervals"]).Count > 0) notes.Add("convert.sprint");
                if (Number(p["landing_seconds"]) != 0) notes.Add("convert.landEnd");
                var here = XY(p["x"], p["y"]);
                // v92's first point on a multi-point farm line is the TP anchor.
                bool zone = (i > 0 || points.Count == 1) && (Number(p["farm_seconds"]) > 0 ||
                    profile != null && (Number(p["farm_fence_radius_m"]) > 0 || ArrayOf(p["soft_fence"]).Count >= 3));
                var station = zone ? Station(p) : null;
                if (!zone && ArrayOf(p["patrol_loop"]).Count > 0) notes.Add("convert.orphanRing");
                bool start = i == 0;
                bool ground = start || (p["ground_arrival"]?.GetValue<bool>() ?? !flying);
                var sequence = ReadActions(p, actions);
                if (start && (inferred || !actions && flying)) sequence.Insert(0, new("takeoff"));
                flying = !ground && !zone;
                foreach (var step in sequence)
                {
                    if (step.Kind == "takeoff") flying = true;
                    if (step.Kind is "land" or "dismount") flying = false;
                }
                bool stop = zone || sequence.Count > 0 || i == points.Count - 1 || p["must_reach"]?.GetValue<bool>() == true;
                var id = Text(p["id"] ?? p["waypoint_id"]);
                var options = new JsonObject();
                foreach (var (key, value) in p)
                    if (key.StartsWith("farm_", StringComparison.Ordinal) || key is "gather_seconds" or "gather_item"
                        or "sprint_intervals" or "landing_seconds" or "realtime_astar" or "track_t" or "must_reach"
                        || !zone && key is "patrol_loop" or "patrol_loop_repeats" or "soft_fence")
                        options[key] = value?.DeepClone();
                var wp = new Waypoint(here.X, here.Y, stop ? WaypointKind.Stop : WaypointKind.Pass, 4,
                    Travel: ground ? Travel.Ground : Travel.Air, Interaction: Text(p["name"]), Station: station,
                    PointId: id.Length > 0 ? id : $"p{i + 1}", Actions: sequence.Count > 0 ? [.. sequence] : null,
                    V92Options: options.Count > 0 ? options : null);
                if (start && (p["departure_ref"] != null || !zone && p["must_reach"]?.GetValue<bool>() != true))
                    wp = Departure(wp, p, here);
                legs.Add(wp);
            }
            if (!legs.Any(w => w.Station != null)) notes.Add("convert.noStations");
            // Preserve the source profile. Only whitelisted rotation fields are read by BattlePlan.
            var retained = profile?.DeepClone().AsObject();
            retained?.Remove("hard_fences");
            if (retained?.Count > 0 || legs.Any(p => p.V92Options != null)) notes.Add("convert.retained");
            var draft = new Route("", name, atlas.Id, atlas.Version, 1, [.. legs], fences, [],
                Purpose: RoutePurpose.Mixed, FarmVersion: 1, FarmOrigin: profile == null ? "v92-patrol" : "v92-farm",
                SourceId: Text(obj["id"]), FarmOptions: profile == null ? null : Options(profile, notes, true),
                V92Profile: retained?.Count > 0 ? retained : null);
            return (WithCircuits(draft.Checked(atlas)), null);
        }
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
            bool takeoff = inferred && i == 0;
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
            var station = (i > 0 || points.Count == 1) && Number(p["farm_seconds"]) > 0 ? Station(p) : null;
            bool start = i == 0;
            var kind = start && flying ? WaypointKind.Takeoff :
                must || station != null || land || i == points.Count - 1 ? WaypointKind.Stop : WaypointKind.Pass;
            var wp = new Waypoint(here.X, here.Y, kind, start && flying ? 16 : 4,
                Travel: flying && !start ? Travel.Air : Travel.Ground, Interaction: Text(p["name"]),
                AltitudeSeconds: seconds, AltitudeMode: altitude, Station: land ? null : station);
            if (start && station == null && !must) wp = Departure(wp, p, here);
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
        if (farm) route = WithCircuits(route);
        if (fences.Length > 0)
        {
            var planner = new GroundPlanner(atlas, route, map.NavMesh);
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

        Waypoint Departure(Waypoint wp, JsonObject p, WorldPoint here)
        {
            var reference = p["departure_ref"];
            var pin = reference == null ? here : XY(reference["x"], reference["y"]);
            if (pin.DistanceTo(here) > atlas.MetersPerPixel) throw new DataError("convert.departure");
            var boss = map.Origins.FirstOrDefault(b => b.Teleport?.DistanceTo(pin) < .25);
            if (boss != null && Text(reference?["kind"]) != "teleport")
                return wp with { X = boss.X, Y = boss.Y, Teleport = pin, BossName = boss.BossName, BossLocale = boss.BossLocale };
            if (Text(reference?["kind"]) != "boss" && map.Nodes.Any(n => n.DistanceTo(pin) < .25))
                return wp with { Teleport = pin };
            notes.Add("convert.manual");
            return wp;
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
        Route WithCircuits(Route source)
        {
            var result = source.Points.ToArray();
            GroundPlanner? planner = null;
            double inset = Number(profile?["patrol_loop_inset"], .4);
            for (int i = 0; i < result.Length; i++)
            {
                var point = result[i];
                if (point.Station is not { Sweep: null, Laps: > 0 } site ||
                    !explicitZones.Contains(site) || site.Inner == null && site.Soft <= 0) continue;
                planner ??= new GroundPlanner(atlas, source, map.NavMesh);
                var ring = planner.SuggestCircuit(point, cancel, inset is > 0 and < 1 ? inset : .4);
                if (ring.Length == 0) { notes.Add("convert.noRing"); continue; }
                if (!mixed && ring.Length >= 128) { notes.Add("convert.noRing"); continue; }
                result[i] = point with { Station = site with { Sweep = mixed ? ring : [.. ring, ring[0]], ClosedSweep = mixed } };
                notes.Add("convert.autoRing");
            }
            return (source with { Points = result }).Checked(atlas);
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
            if (!mixed && laps == 0 && sweep != null) notes.Add("convert.laps");
            string mode = Text(p["boss_zone_mode"]);
            var station = new FarmStation(Math.Max(mixed ? 0 : 1, Integer(duration)), Integer(radius), mode == "" ? "auto" : mode,
                Inner: Line(p["soft_fence"]), Sweep: sweep, Laps: !mixed && laps == 0 ? 1 : laps,
                Search: mixed ? "sweep" : null, Combat: mixed ? "normal" : null, ClosedSweep: mixed && sweep != null,
                BossCampKills: Integer(Number(p["boss_camp_kills"], 5)), BossRespawnS: Number(p["boss_respawn_s"], 60),
                BossDailyLimit: Integer(Number(p["boss_daily_limit"], 5)));
            if (station.Inner != null || Number(p["farm_fence_radius_m"]) > 0 || Number(profile?["fence_radius_m"]) > 0)
                explicitZones.Add(station);
            return station;
        }
    }

    private static List<FarmAction> ReadActions(JsonObject p, bool versioned)
    {
        List<FarmAction> result = [];
        foreach (var action in ArrayOf(p["actions"]))
        {
            if (!versioned) throw new DataError("convert.action");
            string kind = Text(action?["kind"]);
            if (kind is "ascend" or "descend")
            {
                double seconds = Number(action?["seconds"]);
                if (seconds <= 0) throw new DataError("route.flight");
                result.Add(RouteMovement.Lift(kind == "ascend" ? seconds : -seconds, Mode(action?["mode"], seconds)));
            }
            else result.Add(new(kind));
        }
        double signed = Number(p["altitude_seconds"]);
        if (signed != 0 && !result.Any(a => a.Kind is "ascend" or "descend"))
            result.Add(RouteMovement.Lift(signed, Mode(p["altitude_mode"], Math.Abs(signed))));
        return result;

        static AltitudeMode Mode(JsonNode? node, double seconds) => Text(node) switch
        {
            "smooth" => AltitudeMode.Smooth, "stop" => AltitudeMode.Stop,
            "" => seconds <= 3 ? AltitudeMode.Smooth : AltitudeMode.Stop,
            _ => throw new DataError("route.flight")
        };
    }

    private static FarmPreset Options(JsonObject profile, HashSet<string> notes, bool mixed = false)
    {
        var raw = ArrayOf(profile["actions"]);
        string[] axis = raw.Take(48).Select(k => BattleSequence.Normalize(Text(k))).ToArray();
        bool smart = profile["smart_mash"]?.GetValue<bool>() ?? false;
        if (raw.Count > 48) notes.Add("convert.limits");
        if (axis.Length > 0 && !BattleSequence.Valid(axis))
        {
            if (!smart) throw new DataError("convert.axis");
            axis = [];
            notes.Add("convert.axisSkipped");
        }
        if (!smart && axis.Length == 0) axis = ["E", "R", "attack", "attack", "attack"];
        int interval = Integer(Number(profile["step_interval_ms"], 140));
        int retry = Integer(Number(profile["death_retry_count"]));
        string loop = Text(profile["loop_mode"]);
        int rounds = loop == "rounds" ? Integer(Number(profile["loop_value"], 1)) : 1;
        if (loop is not ("" or "once" or "rounds") || rounds is < 1 or > 999) notes.Add("convert.rounds");
        int minDelay = mixed ? 40 : 180;
        int maxDelay = mixed ? 1000 : 5000;
        if (interval < minDelay || interval > maxDelay || retry is < 0 or > 2) notes.Add("convert.limits");
        if (Number(profile["lmb_hold_s"], .65) is < .15 or > 2) notes.Add("convert.holdLimit");
        if (profile["target_species"] is JsonArray { Count: > 0 }) notes.Add("convert.species");
        return new(smart, axis.Length == 0 ? null : axis, Math.Clamp(interval, minDelay, maxDelay),
            Math.Clamp(retry, 0, 2), rounds is >= 1 and <= 999 ? rounds : 1, mixed ? null : BattlePlan.Extract(profile));
    }
}
