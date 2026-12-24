using System.Text.Json;
using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void PlaylistRoundTrip()
    {
        var a = new Route("a", "A", "felis", "1", 1, [], Flight: true, Purpose: RoutePurpose.FarmShiny);
        var b = a with { Id = "b", Name = "B" };
        var c = a with { Id = "c", Name = "C", Flight = false, Purpose = RoutePurpose.Patrol };
        var batch = new Job("farm_shiny", Rounds: 3, IntervalSec: 12, Lines: ["b", "a"]);
        Job[] queue = [batch, new("patrol", "c"), new("farm", "c"), new("rewards")];
        Dictionary<string, Route> source = new() { ["a"] = a, ["b"] = b, ["c"] = c };
        Check(PlaylistRoutes.Map([batch], id => source[id]) == "felis", "S-only playlist carries its map");
        var mix = MixedRoute.FromFarm(c with { Points = [new Waypoint(1, 2, Station: new(10, 0, 0))] });
        source["mix"] = mix;
        Check(PlaylistRoutes.Map([batch with { Lines = ["b", "mix", "a"] }], id => source[id]) == "felis",
            "one S batch can reference a mixed station between two original S lines");
        var packed = queue.Select(job => PlaylistRoutes.Bind(job, id => $"routes/{id}.json")).ToArray();
        Check(PlaylistRoutes.Bind(batch with { SourcePack = new("abc", "1.0") }, id => id).SourcePack == null,
            "playlist export drops local origin after checking the source version");
        var read = JsonSerializer.Deserialize<Job[]>(JsonSerializer.Serialize(packed, JsonFile.Options), JsonFile.Options)!;
        Check(read[0].Lines is ["routes/b.json", "routes/a.json"] && read[1].RouteId == "routes/c.json",
            "playlist embeds single and multiple references in order");
        var opened = read.Select(job => PlaylistRoutes.Open(job, "abc")).ToArray();
        string Key(string file) => PlaylistRoutes.PackageKey("workshop-abc", file + ".json");
        Check(opened[0].Lines!.SequenceEqual([Key("b"), Key("a")]) && opened[0] is { Rounds: 3, IntervalSec: 12 }
            && opened[1].RouteId == Key("c") && opened[2].RouteId == Key("c") && opened[3] == queue[3],
            "batch references match the library keys and keep job parameters");
        Check(PlaylistRoutes.Open(batch, "abc").Lines!.SequenceEqual(batch.Lines!) &&
            PlaylistRoutes.Open(read[0], "other").Lines![0] != Key("b"), "external ids stay local, different packs stay distinct");
        var manifest = new PackManifest("abc", "1.0", "A", "author", "playlist", "game", "1.0", "",
            new() { ["playlist.json"] = "", ["routes/a.json"] = "", ["routes/c.json"] = "" });
        bool Mismatch(Job job, string? active)
        {
            try { PlaylistRoutes.CheckVersion(job, manifest, active); }
            catch (DataError e) { return e.Key == "pack.routeUnavailable"; }
            return false;
        }
        Check(Mismatch(opened[1], "2.0") && Mismatch(opened[2], null) && Mismatch(opened[0], "2.0"),
            "upgraded or inactive releases cannot replace embedded patrol, farm or second batch lines");
        Check(!Mismatch(opened[1], "1.0") && !Mismatch(opened[3], "2.0") && !Mismatch(batch, null) &&
            !Mismatch(PlaylistRoutes.Open(read[1], "abc-other"), "2.0"),
            "rollback, unrelated tasks and lines outside the original playlist remain usable");
        var settings = new FarmOverrides(Smart: false, Axis: ["E", "attack"], Scan: true);
        var legacy = read[0] with { RouteId = "unused-local-id", Party = new(2, 1, 3), FarmSettings = settings };
        var imported = PlaylistRoutes.Open(legacy, "abc");
        Check(imported.Party == legacy.Party && imported.FarmSettings == settings &&
            imported.Lines!.SequenceEqual([Key("b"), Key("a")]), "opening an older pack keeps its overrides");
        var ground = queue[2] with { Axis = ["Q"], Delay = 350, FarmSettings = settings };
        var exported = new[] { imported, ground }.Select(job => PlaylistRoutes.Bind(job,
            id => id == Key("b") ? "routes/b.json" : id == Key("a") ? "routes/a.json" : $"routes/{id}.json")).ToArray();
        var json = JsonSerializer.SerializeToElement(exported, JsonFile.Options);
        Check(json.EnumerateArray().All(j => !j.TryGetProperty("party", out _) && !j.TryGetProperty("farmSettings", out _)) &&
            exported[0] is { RouteId: "", Lines: ["routes/b.json", "routes/a.json"], Rounds: 3, IntervalSec: 12 } &&
            exported[1] is { RouteId: "routes/c.json", Axis: ["Q"], Delay: 350 },
            "re-export omits local overrides and stale ids while preserving the authored task");
        Check(imported.Party == legacy.Party && imported.FarmSettings == settings && ground.FarmSettings == settings &&
            imported.Lines!.SequenceEqual([Key("b"), Key("a")]) && ground.RouteId == "c", "export leaves the queue intact");
        bool Bad(Job job, string key)
        {
            try { PlaylistRoutes.Map([job], id => source.GetValueOrDefault(id) ?? throw new DataError("route.missing")); }
            catch (DataError e) { return e.Key == key; }
            return false;
        }
        Check(Bad(batch with { Lines = ["a", "c"] }, "route.purpose") &&
            Bad(batch with { Lines = ["a", "missing"] }, "route.missing"), "check every entry, including the second one");
        source["b"] = b with { MapId = "sprout-valley" };
        Check(Bad(batch, "error.job") &&
            PlaylistRoutes.Map([batch with { Lines = ["b"] }, queue[1]], id => source[id]) == "",
            "one map per batch, many maps per playlist");
    }
}
