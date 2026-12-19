using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void DiscoveryGroups()
    {
        DateTimeOffset noon = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
        DiscoveryMeasurement Sample(long id, double x, int rank = 205, DiscoveryProof? proof = null) =>
            new(new(id, noon, "discovery.special", new(x, 100), "felis", "patrol:7", ""), rank, proof);
        static DiscoveryProof Track(string id, params string[] peers) => new(id, peers, 0, 900, null, null);
        static long[] Ids(params DiscoveryMeasurement[] rows) => KiboResources.Group(rows).Rows.Select(d => d.Id).ToArray();

        var a = Sample(1, 100, 208);
        var b = Sample(2, 103);
        var reset = new DateTimeOffset(2026, 12, 16, 4, 0, 0, TimeSpan.FromHours(8));
        var beforeReset = reset.AddTicks(-1);
        Check(Ids(a, b with { Item = b.Item with { Time = beforeReset } }).Length == 1, "midnight keeps the same scan day");
        var refreshed = KiboResources.Group([a with { Item = a.Item with { Time = beforeReset, Review = "caught" } },
            b with { Item = b.Item with { Time = reset } }]);
        Check(refreshed.Rows.Count == 2 && refreshed.OverlayPins(new("felis"), true, true,
            DiscoverySnapshot.ScanDay(reset)).Single().Id == 2, "04:00 rescan survives previous collection");
        var farm = b with { Item = b.Item with { Plugin = "farm" } };
        Check(Ids(a, farm).Length == 2, "farm evidence must survive a nearby patrol fix");
        var alert = farm with { Item = farm.Item with { Id = 15, Detail = "encounter|3|unknown" } };
        var snapshot = KiboResources.Group([a, farm, alert]);
        Check(snapshot.Rows.Count == 3 && !snapshot.Measurements.ContainsKey(15),
            "a battle alert is independent evidence, never a habitat fix");
        var note = a.Item with { Detail = "discovery.near|12|7|review" };
        Check(DiscoveryCounts.Read(note) is { Key: "discovery.near", Mini: 12, World: 7, Reviewed: true },
            "localized evidence keeps independent counts");
        Check(DiscoveryCounts.Read(note with { Source = "manual" }) == null &&
            DiscoveryCounts.Read(note with { Detail = "previous note" }) == null, "preserve existing personal text");
        Check(Ids(a, b, Sample(3, 106)).SequenceEqual([3L, 1]), "strongest anchor prevents chained merging");
        Check(Ids(a, b with { Item = b.Item with { Kind = "discovery.egg" } }).Length == 2, "egg and special");
        Check(Ids(a, b with { Item = b.Item with { MapId = "sprout-valley" } }).Length == 2, "map scope");
        Check(Ids(a, b with { Item = b.Item with { Time = noon.AddDays(1) } }).SequenceEqual([2L, 1]), "day scope");
        Check(Ids(a, b with { Item = b.Item with { Source = "manual" } }).Length == 2, "manual entry");
        Check(Ids(a, b with { Item = b.Item with { Source = "patrol:8" } }).SequenceEqual([1L]), "same day across runs");
        var scanned = note with { Source = KiboResources.Origin(19, exploring: true) };
        Check(KiboResources.RunId(scanned) == 19 && DiscoveryCounts.Read(scanned)?.World == 7, "exploration evidence");
        Check(Ids(a, b with { Item = b.Item with { Source = scanned.Source } }).SequenceEqual([1L]), "patrol and exploration deduplicate");
        Check(KiboResources.RunId(note with { Source = "explore:0" }) == null, "reject invalid exploration origin");
        Check(Ids(a, Sample(3, 106), Sample(4, 103, 102)).Length == 2, "ambiguous bearing between sites");
        var left = Sample(1, 100, 208, Track("l", "r"));
        var right = Sample(2, 101, 207, Track("r"));
        Check(Ids(left, right).Length == 2, "co-visible tracks stay independent");
        var image = Track("img") with { Image = "identical", Origin = new(92, 96) };
        Check(Ids(a with { Proof = image }, Sample(3, 350, 201, image with { Origin = new(342, 96) }))
            .SequenceEqual([1L]), "one view cannot substantiate remote coordinates");
        var early = Track("before") with { LastPoint = new(102, 100) };
        var later = Track("after") with { FirstPoint = new(103, 100), FirstMs = 950, LastMs = 1400 };
        var revisit = later with { FirstPoint = new(107.9, 100), FirstMs = 3506, LastMs = 5100 };
        Check(Ids(a with { Proof = early }, Sample(2, 104.7, 202, revisit)).Length == 1, "nearby repeat after braking");
        Check(Ids(a with { Proof = early }, Sample(2, 104.7, 202, revisit with { Peers = ["before"] })).Length == 2,
            "same-frame neighbors stay independent across reacquisition");
        Check(Ids(a with { Proof = early }, Sample(2, 107, 202, revisit)).Length == 2, "no broad merge beyond six metres");
        Check(Ids(a with { Proof = early }, Sample(2, 106, 204, later)).Length == 1, "moving near-field handoff");
        Check(Ids(a with { Proof = early }, Sample(2, 106, 204, later with { FirstMs = 5000, LastMs = 5100 }))
            .Length == 2, "no handoff across long gap");
        var first = Sample(49, 105.59, 202, early);
        var second = Sample(50, 100, 206, revisit);
        var best = Sample(55, 100.39, 208, Track("next"));
        best = best with { Item = best.Item with { Source = "patrol:8" } };
        var merged = KiboResources.Group([best, second, first]);
        Check(merged.Rows.Single().Id == 55 && merged.IsFirstSighting(49) && !merged.IsFirstSighting(55),
            "001 stronger second lap must not split the original handoff or replay the alert");
        Check(Ids(best, first).Length == 2 &&
            KiboResources.Group([best, first], _ => "shared").Rows.Count == 1 &&
            KiboResources.Group([best, first], m => m.Item.Source).Rows.Count == 2,
            "cross-lap extension needs a unique common habitat");
        Check(KiboResources.Group([best, first with { Item = first.Item with { Review = "caught" } }],
            _ => "shared").Rows.Single() is { Id: 49, Review: "caught" }, "preserve reviewed evidence");
        Check(KiboResources.Group([best, second, first with { Proof = early with { Peers = ["after"] } }],
            _ => "shared").Rows.Count == 2, "shared habitat never overrides simultaneous sightings");
    }

    private static void KiboAssociations(KiboResources service)
    {
        const string mapId = "felis";
        DateTimeOffset time = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
        static KiboSite Site(string id, double x, double y = 100, string kind = "special") =>
            new(id, kind, "", id, x, y, 1, false, null, []);
        DiscoveryMeasurement Observed(long id, double x, int quality = 206, DiscoveryProof? proof = null) =>
            new(new(id, time, "discovery.special", new(x, 100), mapId, $"patrol:{id}", "measured"), quality, proof);
        static DiscoverySnapshot Batch(params DiscoveryMeasurement[] all) =>
            new(all.Select(s => s.Item).ToArray(), all.ToDictionary(s => s.Item.Id));
        KiboMap atlas = new(mapId, "test", [
            Site("a", 100), Site("b", 200), Site("c", 205),
            Site("d", 300), Site("boss", 305, kind: "boss"), Site("e", 400), Site("reward", 400, 120, "boss"),
            Site("f", 500), Site("g", 600), Site("h", 611), Site("i", 700),
            Site("j", 800), Site("k", 812), Site("l", 900), Site("middle", 900, 110, "boss")
        ]);
        var stable = new DiscoveryProof("near", [], 100, 2500, new(506.9, 100), new(507.2, 100));
        var batch = Batch(Observed(1, 104.1), Observed(2, 200.5), Observed(3, 305), Observed(4, 401),
            Observed(5, 507, 204, stable), Observed(6, 604.9), Observed(7, 706.1),
            Observed(8, 801), Observed(9, 811), Observed(10, 901));
        var list = service.MapPage(batch, 1, 100, _ => atlas);
        var markers = list.Items.ToDictionary(d => d.Id);
        Check(list.Total == 10 && markers[1] is { Position.X: 104.1, Habitat: { X: 100 }, Association: "matched" },
            "legacy measured position and independently anchored display point");
        Close(markers[1].Habitat!.Distance, 4.1, "offset from habitat");
        Check(markers[2].Association == "ambiguous" && markers[6].Association == "ambiguous",
            "ambiguous competing sites include the runner-up outside the accepted radius");
        Check(markers[3].Association == "boss" && markers[4].Association == "boss" &&
            markers[10].Association == "matched", "boss and its reward compete without blocking an entire strip");
        Check(markers[5].Habitat?.Id == "f" && markers[7].Association == "far",
            "only a stable direct track may extend the match");
        Check(markers[8].Habitat?.Id == "j" && markers[9].Habitat?.Id == "k",
            "two distinct neighboring markers retain individual sites");
        var l = Observed(11, 98, 206, stable with { Track = "L", Peers = ["R"] });
        var r = Observed(12, 102, 206, stable with { Track = "R", Peers = ["L"] });
        var peerBatch = Batch(l, r);
        Check(service.MapPage(peerBatch, 1, 1, _ => atlas).Items is [{ Habitat: null, Association: "occupied" }] &&
            service.MapPage(peerBatch, 2, 1, _ => atlas).Items is [{ Habitat: null, Association: "occupied" }],
            "a station claimed by two distinct same-day sightings is never assigned twice across pages");
        var differentDay = r with { Item = r.Item with { Time = time.AddDays(-1) } };
        var otherMap = r with { Item = r.Item with { MapId = "sprout-valley", Id = 13 } };
        var split = service.MapPage(Batch(l, differentDay, otherMap), 1, 10, key => atlas with { MapId = key });
        Check(split.Items.All(d => d.Habitat?.Id == "a"), "map and date have independent claims");
        KiboAssociation Single(DiscoveryMeasurement measure) => service.Association(atlas, Batch(measure), measure.Item);
        Check(Single(Observed(14, 102, 0)).Association == "unverified", "missing quality is not a position fix");
        Check(Single(Observed(15, 104.1, 103)).Habitat == null && Single(Observed(16, 103.9, 103)).Habitat != null,
            "bearing intersections require tighter proximity");
        Check(Single(Observed(17, 507, 204, stable with { LastPoint = new(510, 100) })).Habitat == null,
            "drifting evidence cannot expand the match");
        Check(Single(Observed(18, 720, 208)).Association == "far", "no forced match for a distant site");
        Check(service.Association(new(mapId, "", []), Batch(l), l.Item).Association == "unavailable",
            "missing catalog still returns the measurement");
    }
}
