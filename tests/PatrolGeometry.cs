using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void PatrolGeometry()
    {
        const string egg = "discovery.egg", special = "discovery.special";
        static PatrolMark Mark(string id, double dx, double dy, string kind = egg, bool world = false) =>
            new(id, kind, dx, dy, .88, world, false);
        static PatrolSample At(int ms, double x, double y, params PatrolMark[] marks) =>
            new(ms, DateTimeOffset.UnixEpoch.AddMilliseconds(ms), new(x, y), .9, 0, null, marks);
        static PatrolMark Ray(string id, double x, double y)
        {
            double k = 69 / double.Hypot(200 - x, 200 - y);
            return Mark(id, (200 - x) * k, (200 - y) * k);
        }
        var atlas = new AtlasInfo();
        var boundary = new PatrolSurvey(atlas, .5845, []);
        boundary.Add(At(0, 100, 100, Mark("near", -3.47, 62.41, world: true), Mark("rim", 64, 0)));
        boundary.Add(At(200, 100, 100));
        var fixes = boundary.Solve();
        Check(fixes.Single(f => f.Kind == egg).Position.DistanceTo(new(100 - 3.47 * .5845, 100 + 62.41 * .5845)) < .001 &&
            fixes.Single(f => f.Proof.Track == "rim").Proof.Estimate is { } span && span.Start != span.End &&
            boundary.Samples[1].Eggs == 0, "direct icon position, clipped bearing and zero count");
        var crossing = new PatrolSurvey(atlas, 1, []);
        crossing.Add(At(0, 100, 200, Ray("a", 100, 200)));
        crossing.Add(At(800, 120, 150, Ray("b", 120, 150)));
        crossing.Add(At(1600, 180, 100, Ray("c", 180, 100)));
        Check(crossing.Solve() is [{ Kind: egg, Position: var p, Proof.Aliases.Length: 2 }] &&
            p.DistanceTo(new(200, 200)) < .01, "three independent fragments intersect without world votes");
        var uncertain = new PatrolSurvey(atlas, 1, [Site("left", 180, kind: "egg"), Site("right", 200, kind: "egg")]);
        for (int i = 0; i < 12; i++) uncertain.Add(At(i * 200, 100, 100, Mark("a", 69, 0, world: true)));
        Check(uncertain.Solve() is [{ Kind: KiboResources.SuspectEgg, Site: null }], "stationary hold cannot resolve collinear eggs");
        var unique = new PatrolSurvey(atlas, 1, [Site("left", 180, kind: "egg")]);
        unique.Add(At(0, 100, 100, Mark("a", 69, 0, world: true)));
        Check(unique.Solve() is [{ Kind: KiboResources.SuspectEgg, Site: "left" }], "single supported ray is a candidate");
        var peers = new PatrolSurvey(atlas, 1, []);
        peers.Add(At(0, 100, 100, Mark("a", 20, 1), Mark("b", 20, 3)));
        Check(peers.Solve().Count == 2, "same-frame peers never collapse");
        var conflict = new PatrolSurvey(atlas, 1, [Site("unique", 180, kind: "egg")]);
        conflict.Add(At(0, 100, 100, Mark("west", 69, 1), Mark("east", 69, -1)));
        var separate = conflict.Solve();
        Check(separate.Count == 2 && separate.All(f => f.Site == null), "one site cannot account for co-visible peers");
        var outlier = new PatrolSurvey(atlas, 1, []);
        outlier.Add(At(0, 100, 200, Ray("fit", 100, 200)));
        outlier.Add(At(200, 120, 150, Ray("fit", 120, 150)));
        outlier.Add(At(400, 180, 100, Ray("fit", 180, 100)));
        outlier.Add(At(600, 190, 90, Mark("fit", -69, 0)));
        Check(outlier.Solve() is [{ Position: var fitted }] && fitted.DistanceTo(new(200, 200)) < .01,
            "outlier cannot drag a supported forward intersection");
        var reviewed = new PatrolSurvey(atlas, 1, []);
        reviewed.Add(At(0, 100, 100, Mark("still", 70, 0, special, true)));
        reviewed.Add(At(3000, 100, 100) with { Approved = ["still"] });
        Check(reviewed.Solve() is [{ Kind: special, Proof.Estimate: not null }],
            "successful review preserved without a final visible mark");
        Check(unique.ReviewEggSite(new(100, 100), 69, 0) == new WorldPoint(180, 100) &&
            unique.ReviewEggSite(new(100, 100), -69, 0) == null &&
            unique.ReviewEggSite(new(100, 100), 62, 0) == null &&
            uncertain.ReviewEggSite(new(100, 100), 69, 0) == null &&
            new PatrolSurvey(atlas, 1, [Site("e", 180, kind: "egg"), Site("sp", 210)])
                .ReviewEggSite(new(100, 100), 69, 0) == null,
            "glow-only review requires a unique forward egg site and excludes competing special markers");
        var live = new PatrolFix(egg, new(180, 100), 108, "", new("live", [], 100, 22200, null, null),
            DateTimeOffset.UnixEpoch);
        var weak = new DiscoveryProof("weak", [], 13100, 13100, null, null, Estimate: new(new(145, 100), new(272, 100)));
        Check(PatrolSurvey.CoversEgg([live], weak) &&
            !PatrolSurvey.CoversEgg([live], weak with { Peers = ["live"] }) &&
            !PatrolSurvey.CoversEgg([live, live with { Position = new(210, 100) }], weak),
            "only uniquely explained replay signals can be discarded before writing the journal");
        var moving = new PatrolSurvey(atlas, 1, [Site("spawn", 120)]);
        moving.Add(At(0, 100, 100, Mark("roaming", 20, 0, special, true), Mark("egg", 20, 0, world: true)));
        moving.Add(At(1200, 101, 100, Mark("roaming", 21, 0, special, true), Mark("egg", 19.5, 0, world: true)));
        moving.Add(At(2400, 103, 100, Mark("roaming", 22, 0, special, true), Mark("egg", 17, 0, world: true)));
        var pair = moving.Solve();
        Check(pair.Single(f => f.Kind == special) is { Position.X: 125, Proof.LastMs: 2400 } &&
            Math.Abs(pair.Single(f => f.Kind == egg).Position.X - 120.1667) < .001,
            "moving creature follows latest direct observation while stationary egg averages fixes");
    }
}
