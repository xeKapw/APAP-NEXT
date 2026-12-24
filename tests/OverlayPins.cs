using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void OverlayPins()
    {
        Check(OverlayEdge.Project(20, 40, 320, 16, 24) == null && OverlayEdge.Project(0, 0, 320, 16, 24) == null, "visible pins stay in place");
        Check(OverlayEdge.Project(0, -288, 320, 16, 24) == (0, -144), "north edge relative to player");
        Check(OverlayEdge.Project(-288, 144, 320, 16, 24) == (-144, 72), "preserve bearing at west edge");
        var diagonal = OverlayEdge.Project(500, 500, 320, 16, 24)!.Value;
        Close(diagonal.X, 136 + 8 / Math.Sqrt(2), "icon inside rounded corner");
        Close(diagonal.X, diagonal.Y, "corner preserves diagonal bearing");
        string? Region(params string[] keys) => OverlayRegion.Read(keys, false);
        Check(Region("mapSwitch", "mapName.sprout-valley") == "sprout-valley", "browse valley over selected city");
        Check(Region("mapSwitch", "mapName.felis") == "felis", "browse city over selected valley");
        Check(Region("worldTitle", "felisCard", "mapName.felis") == null, "world card is not a region title");
        Check(Region("mapSwitch", "mapName.felis", "mapName.sprout-valley") == null, "conflicting regions suppress pins");
        Check(Region("mapSwitch", "mapTools") == "", "missing title requires terrain verification");
        Check(OverlayRegion.Card(["worldTitle", "felisCard"], "felis") == "felisCard" &&
            OverlayRegion.Card(["worldTitle", "sproutCard"], "sprout-valley") == "sproutCard",
            "a single recognized destination card suffices on the world map");
        Check(OverlayRegion.Card(["mapSwitch", "worldTitle", "felisCard"], "felis") == null &&
            OverlayRegion.Card(["worldTitle", "sproutCard"], "felis") == null &&
            OverlayRegion.Card(["worldTitle", "danger", "felisCard"], "felis") == null &&
            OverlayRegion.Card(["worldTitle", "mapName.felis"], "felis") == null,
            "a regional title, unrelated card or danger prompt cannot trigger selection");
        Check(OverlayRegion.WrongRegion(["mapSwitch", "mapName.felis"], "sprout-valley") &&
            !OverlayRegion.WrongRegion(["mapSwitch", "mapName.felis", "mapName.sprout-valley"], "felis") &&
            !OverlayRegion.WrongRegion(["mapSwitch"], "felis"), "only an unambiguous wrong region forces the selector");
        Check(Geometry.AwaitTeleport(100, 1768) && Geometry.AwaitTeleport(100, 3099) &&
            !Geometry.AwaitTeleport(100, 3100), "allow three seconds of captured frames after a teleport click");
        Check(OverlayRegion.LoadingView("ap.unknown", "ap.unknown", false, false) &&
            OverlayRegion.LoadingView("ap.world", null, false, false) &&
            !OverlayRegion.LoadingView("ap.unknown", "ap.unknown", false, true) &&
            !OverlayRegion.LoadingView("ap.unknown", "ap.reconnect", false, false) &&
            !OverlayRegion.LoadingView("ap.unknown", "ap.cost", false, false) &&
            !OverlayRegion.LoadingView("ap.world", null, true, false), "loading art never overrides explicit prompts or a world HUD");
        var trail = new PatrolTrail();
        var first = trail.Read(1, 1, 2, [new(1, 1), new(2, 2)]);
        Check(first == trail.Read(1, 1, 2, []), "unchanged trail reuses snapshot");
        Check(first == trail.Read(1, 1, 3, [new(2, 2, true)]), "stationary pulse keeps the same rendered path");
        Check(trail.Read(1, 1, 4, [new(2, 2), new(2, 2, true), new(3, 3)]).Length == 3 && first.Length == 2,
            "rolling samples append without duplicating pulse or mutating published trail");
        Check(trail.Read(1, 1, 9, [new(4, 4)]).Length == 1, "missing history breaks trail");
        Check(trail.Read(1, 2, 1, [new(5, 5)]).Single().X == 5, "next patrol round clears trail");
        Check(trail.Read(2, 2, 1, [new(6, 6)]).Single().X == 6, "next run clears trail");
        var segmentTrail = new PatrolTrail();
        Check(segmentTrail.Read(2, 2, 2, [new(6, 6), new(80, 90), new(81, 90)])
            .SequenceEqual([new WorldPoint(80, 90), new WorldPoint(81, 90)]),
            "new chest segment excludes the previous departure from the rolling track");
        Discovery Pin(long id, string kind, string? review = null) => new(id, DateTimeOffset.UnixEpoch,
            kind, new(250, 400), "felis", "mini", "", review);
        var found = new DiscoverySnapshot([
            Pin(1, "discovery.egg"), Pin(2, "discovery.special"), Pin(3, "discovery.egg", "caught"),
            Pin(4, "discovery.special", "falsePositive"), Pin(5, "discovery.special") with { Detail = "encounter|unknown" },
            Pin(6, "discovery.egg") with { MapId = "sprout-valley" }, Pin(7, "discovery.egg") with { Position = new(-1, 25) }
        ], new Dictionary<long, DiscoveryMeasurement>());
        var atlas = new AtlasInfo("felis");
        var day = DiscoverySnapshot.ScanDay(DateTimeOffset.UnixEpoch);
        Check(found.OverlayPins(atlas, true, true, day).Select(d => d.Id).SequenceEqual([1L, 2L]), "overlay filters reviews and locations");
        Check(found.OverlayPins(atlas, true, false, day).Single().Id == 1, "only eggs");
        Check(found.OverlayPins(atlas, false, true, day).Single().Id == 2, "only specials");
        Check(found.OverlayPins(atlas, true, true, day, includeCaught: true).Select(d => d.Id).SequenceEqual([1L, 2L, 3L]),
            "capture toggle includes caught points and excludes false positives and other maps");
        Check(found.OverlayPins(new(), true, true, day).Single().Id == 6, "overlay switches atlas");
        Check(found.OverlayPins(atlas, true, true, day.AddDays(1)).Length == 0, "both scan layers expire");
        var scanPins = found with { Rows = [.. found.Rows, Pin(8, "discovery.special") with { Source = "farm_shiny:A:8" }] };
        Check(scanPins.OverlayPins(atlas, false, true, day).Length == 2 &&
            scanPins.OverlayPins(atlas, false, true, day, OverlaySource.Shiny).Single().Id == 8 &&
            scanPins.OverlayPins(atlas, false, true, day, OverlaySource.Patrol).Single().Id == 2, "special pins follow active task");
        var reset = new DateTimeOffset(2026, 12, 20, 4, 0, 0, TimeSpan.FromHours(8));
        Check(DiscoverySnapshot.ScanDay(reset.ToUniversalTime()) == reset.Date &&
            DiscoverySnapshot.ScanStartMs(reset.ToOffset(TimeSpan.FromHours(-5))) == reset.ToUnixTimeMilliseconds(),
            "discovery reset follows Beijing even for foreign timestamps");
        Check(DiscoverySnapshot.ScanStartMs(reset) == reset.ToUnixTimeMilliseconds() &&
            DiscoverySnapshot.ScanStartMs(reset.AddMilliseconds(-1)) == reset.AddDays(-1).ToUnixTimeMilliseconds(), "line holds reset at 04:00");
        var pose = new OverlayPose();
        Check(pose.Read(1499, 1000, new(1, 2)) == (new WorldPoint(1, 2), false) &&
            pose.Read(1500, 0, null) == (new WorldPoint(1, 2), true) && pose.Read(2000, 1000, new(1, 2)).Point == null,
            "overlay fades from measurement time and stale samples never extend it");
        pose.Read(2100, 2100, new(1, 2));
        pose.Reset();
        Check(pose.Read(2150, 0, null).Point == null, "overlay clears on transition");
        var node = new WikiPoint("test", "felis", "kibo", "ABC", 3541.572, 6129.9524);
        var pos = node.Position(atlas);
        Check(Math.Abs(pos.X / atlas.MetersPerPixel - 3541.57) < .01 && Math.Abs(pos.Y / atlas.MetersPerPixel - 2062.05) < .01, "wiki to atlas orientation");
        var wiki = new WikiMap("1", default, [node, node with { Id = "2", Layer = "chest" }, node with { Map = "sprout-valley" }]);
        Check(wiki.Select(atlas, ["kibo"], null, [], true).Single() == node, "all species on active atlas");
        Check(!wiki.Select(atlas, ["kibo"], null, ["test"], true).Any(), "hide completed wiki point");
        Check(wiki.Select(atlas, ["kibo", "chest"], [], ["2"], false).Single().Id == "2", "empty slots keep non-species layers");
        var mixed = wiki with { Points = [node, node with { Id = "group", Name = "小浮蝶、幻蝶", Pets = ["1", "2"] }, node with { Id = "single", Name = "浮蝶" }] };
        var slots = WikiMap.Slots([" ABC ", "", "abc", "浮蝶"]);
        Check(slots.Length == 8 && slots[2] == "" && slots[3] == "浮蝶", "dedup keeps slot numbers");
        Check(mixed.Select(atlas, ["kibo"], slots, [], true).Select(p => p.Id).SequenceEqual(["test", "single"]), "union without partial matches");
        Check(mixed.Select(atlas, ["kibo"], ["幻蝶", "小浮蝶"], [], true).Single().Id == "group", "shared spawn once");
        Check(mixed.Select(atlas, ["kibo"], ["幻蝶"], [], true).Single().Pets is ["2"], "only selected portrait on shared spawn");
        Check(mixed.SpeciesNames().Length == 4 && WikiMap.Suggestions(["小浮蝶", "浮云", "浮", "浮蝶"], "浮", ["浮云"]).SequenceEqual(["浮", "浮蝶", "小浮蝶"]), "exact prefix substring and exclude taken");
        var rows = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>("""
            [{"id":"a","category":"capturable_kibo","displayName":"A","map":{"lng":5,"lat":1}},
             {"id":"a:path:0","category":"kibo_spawn","displayName":"A","map":{"lng":4,"lat":1},
              "capture":{"entries":[{"petId":"500313"},{"petId":500313},{"petId":"../bad"},{"petId":"500123"}]}},
             {"id":"b","category":"egg","displayName":"story","map":{"lng":4,"lat":1}},
             {"id":"c","category":"chest","displayName":"invalid","map":{"lng":-1,"lat":1}}]
            """);
        var spawn = WikiDownload.Parse("felis", rows, default, default, default).Single();
        Check(spawn.Id == "felis/a:path:0", "exclude parent, story eggs and invalid coordinates");
        Check(spawn.Pets!.SequenceEqual(["500313", "500123"]), "unique valid portrait IDs in source order");
        Check(WikiMap.Icon("daily_chest") == "chest" && WikiMap.Icon("fixed_egg") == WikiMap.Icon("refresh_egg") &&
            WikiMap.Icon("kibo_puzzle") == "kibo-puzzle", "shared and hyphenated wiki markers");
        var here = new WorldPoint(100, 100);
        var eggScan = Pin(1, "discovery.egg") with { Position = new(145, 160) };
        var specialScan = Pin(2, "discovery.special") with { Position = new(180, 100) };
        var egg = new OverlayPin(eggScan.Position, eggScan.Kind, eggScan);
        var special = new OverlayPin(specialScan.Position, specialScan.Kind, specialScan);
        var caught = egg with { Position = new(130, 100), Done = true };
        var ordinary = new OverlayPin(new(110, 100), "kibo", Wiki: node);
        OverlayPin[] targets = [new(new(101, 100), "chest"), caught, ordinary, special, egg];
        Check(OverlayPin.Nearest(targets, here, maxMeters: 75) == caught, "capture chooses nearest discovery record");
        Check(OverlayPin.Nearest([special, egg], here, maxMeters: 75) == egg, "capture includes exactly 75 meters");
        Check(OverlayPin.Nearest([special, egg], here, maxMeters: 74.99) == null, "capture excludes beyond range");
        Check(OverlayPin.Nearest([caught], here, maxMeters: 75) == caught, "caught target remains available for undo");
        Check(OverlayPin.Nearest(targets, here, "special") == special, "special mode excludes ordinary kibo");
        Check(OverlayPin.Nearest(targets, here, "egg") == egg, "egg mode excludes caught targets");
        Check(OverlayPin.Nearest(targets, here, "both") == egg, "combined mode chooses nearest across both kinds");
        foreach (string layer in new[] { "kibo", "refresh_egg", "fixed_egg" })
        {
            var resource = new OverlayPin(new(101, 100), layer, Wiki: node with { Layer = layer });
            Check(OverlayPin.Nearest([resource, egg], here, maxMeters: 75) == egg, "capture selects discoveries over closer wiki points");
            Check(OverlayPin.Nearest([resource, egg], here, "egg") == egg &&
                OverlayPin.Nearest([resource, egg], here, "both") == egg, "egg tracking selects discoveries over closer wiki points");
            Check(OverlayPin.Nearest([resource], here, maxMeters: 75) == null &&
                OverlayPin.Nearest([resource], here, "both") == null, "wiki points alone give no capture or tracking candidate");
        }
        Check(OverlayPin.Nearest([egg with { Scan = null }], here, maxMeters: 75) == null &&
            OverlayPin.Nearest([special with { Scan = null }], here, "special") == null,
            "capture and tracking require a discovery record");
        Check(OverlayPin.Nearest(targets, here, "none") == null && OverlayPin.Nearest([], here, "both") == null,
            "disabled tracking and missing targets produce no target");
        Check(OverlayPin.NextMode("special") == "egg" && OverlayPin.NextMode("egg") == "both" &&
            OverlayPin.NextMode("both") == "none" && OverlayPin.NextMode("none") == "special", "four tracking modes cycle in order");
        var distant = special with { Position = new(300, 100) };
        KiboSite teleport = new("tp", "tp", "", "", 1100, 400, 0, true, null, []);
        Check(distant.PreferTeleport(here, [teleport], .25), "teleport comparison converts atlas pixels to meters");
        Check(!distant.PreferTeleport(here, [teleport], .5), "teleport comparison uses the current map scale");
        Check(!distant.PreferTeleport(here, [teleport with { X = 800 }], .25), "saving exactly 100 meters gives no teleport hint");
        Check(!distant.PreferTeleport(here, [teleport with { X = 799.96 }], .25) &&
            distant.PreferTeleport(here, [teleport with { X = 800.04 }], .25), "teleport must save more than 100 meters");
        Check(!special.PreferTeleport(here, [teleport with { X = 720 }], .25), "nearby targets stay direct even beside a teleport");
        Check(!distant.PreferTeleport(here, [], .25) &&
            !distant.PreferTeleport(here, [teleport with { Teleportable = false }], .25), "missing or nonteleportable sites give no hint");
    }
}
