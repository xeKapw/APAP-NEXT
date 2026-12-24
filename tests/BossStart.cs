using Apap.Core;
using Apap.Games.AzurPromilia.Vision;
using Apap.Plugins.JapaneseClient;
using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void BossStart()
    {
        AtlasInfo atlas = new("felis", "1", 800, 800, .25, true, "v1");
        WorldPoint pin = new(100, 100), actual = new(92, 170);
        BossDeparture known = new("测试首领", pin, actual, 3);
        BossDepartures data = new("felis", "v1", .25, [known]);
        Waypoint first = new(100, 100, WaypointKind.Takeoff, 16, Interaction: "TP 起点 · 测试首领",
            AltitudeSeconds: 2.65, AltitudeMode: AltitudeMode.Smooth);
        Route original = new("apap-felis-test", "test", "felis", "1", 1, [first,
            new(121, 160, WaypointKind.Pass, Travel: Travel.Air)], Flight: true);
        var derived = data.Resolve(original, atlas).Checked(atlas);
        Check(derived.Points[0] == (first with { Teleport = pin, X = actual.X, Y = actual.Y, BossName = known.Name }),
            "auto departure separates pin and measured takeoff without changing climb");
        Check(original.ClientLocale == "common" && derived.ClientLocale == "zh-CN", "separate named OCR route from common geometry");
        Check((data with { Locale = "ja-JP" }).Resolve(original, atlas).ClientLocale == "ja-JP", "calibration language follows the route");
        Check((derived with { Points = [derived.Points[0] with { BossLocale = null }] }).ClientLocale == "zh-CN",
            "untagged existing names retain their original language");
        Check(original.Points[0] == first && derived.Points[1] == original.Points[1], "source and next leg unchanged");
        var names = new Dictionary<string, string> { [known.Name] = "テスト" };
        var jp = JapaneseClient.ForPatrol(derived, names);
        Check(jp.ClientLocale == "ja-JP" && jp.Points[0] == (derived.Points[0] with { BossName = "テスト", BossLocale = "ja-JP" }) &&
            derived.Points[0].BossName == known.Name && jp.Points[1] == derived.Points[1], "Japanese execution copy preserves source and geometry");
        Check(ReferenceEquals(jp, JapaneseClient.ForPatrol(jp, names)) && ReferenceEquals(original, JapaneseClient.ForPatrol(original, names)),
            "native Japanese and unnamed starts need no translation");
        names.Clear();
        try { JapaneseClient.ForPatrol(derived, names); Check(false, "reject unmapped boss"); }
        catch (DataError ex) { Check(ex.Key == "jp.bossUnknown", "reject unmapped boss"); }
        JapaneseAdaptation();
        foreach (var other in new[] {
            original with { Id = "custom" }, original with { Revision = 2 }, original with { PreviewOnly = true },
            original with { MapId = "sprout-valley" }, original with { Points = [first with { Teleport = pin }] },
            original with { Points = [first with { Interaction = "another" }] },
            original with { Points = [first with { X = 95 }] }
        }) Check(ReferenceEquals(other, data.Resolve(other, atlas)), "keep manual or unrelated start");
        foreach (var other in new[] { data with { Revision = "other" }, data with { MetersPerPixel = .4 },
            data with { Sites = [known, known] }, data with { Sites = [known with { Samples = 2 }] } })
            Check(ReferenceEquals(original, other.Resolve(original, atlas)), "no unverified origin");

        Check(DepartureCheck.LabelMatches(["测试首领"], "测试首领"), "exact boss label");
        var hits = new Dictionary<string, PixelRect> { ["teleport"] = default };
        var detail = new Scene(1, "ap.map", "ap.teleport", hits) { PanelLabels = ["：0．怯影之翼"] };
        Check(DepartureCheck.Matches(detail, true), "fresh boss panel");
        Check(!DepartureCheck.Matches(detail, false), "stale panel rejected");
        hits["teleportTitle"] = default;
        Check(DepartureCheck.Matches(detail with { PanelLabels = [] }, true), "ordinary panel without name");
        foreach (var blocked in new[] { "transportCost", "danger", "customMarker" })
        {
            hits[blocked] = default;
            Check(!DepartureCheck.Matches(detail, true), "reject " + blocked);
            hits.Remove(blocked);
        }
        hits.Remove("teleport");
        Check(!DepartureCheck.Matches(detail, true), "no teleport button");
        var continuity = new PositionContinuity();
        continuity.Reset(pin);
        PositionCheck Sample(long ms, double? heading) => continuity.Check(new(ms, "ap.world", null,
            new Dictionary<string, PixelRect>(), heading), ms, 1, 1, new(pin, .81, .2, false), 10, false);
        Check(Sample(0, null) == PositionCheck.Missing && Sample(3300, null) == PositionCheck.Missing,
            "briefly missing heading does not reopen map");
        Check(Sample(3500, 10) == PositionCheck.Wait && Sample(4200, 11) == PositionCheck.Wait &&
            Sample(5000, 12) == PositionCheck.Accept, "slow stable landing");
        continuity.Reset(pin);
        Check(Sample(0, null) == PositionCheck.Missing && Sample(5600, null) == PositionCheck.Relocate,
            "missing landing heading has bounded wait");
        Check(DepartureCheck.LabelMatches(["測試首領"], "测试首领"), "traditional boss label on shared route");
        Check(DepartureCheck.LabelMatches(["0试首领"], "测试首领"), "boss label with icon-clipped first char");
        Check(DepartureCheck.LabelMatches(["0斗蜥"], "角斗蜥"), "3-char boss label with clipped first char");
        Check(!DepartureCheck.LabelMatches(["0鸡"], "菜鸡"), "2-char boss name never relaxes to single char");
        Check(!DepartureCheck.LabelMatches(["星脉节点"], "测试首领"), "unrelated panel rejected");
    }
}
