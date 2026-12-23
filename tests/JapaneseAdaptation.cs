using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Plugins.DailyChests;
using Apap.Plugins.JapaneseClient;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void JapaneseAdaptation()
    {
        foreach (string name in new[] { "farm/felis/1", "ap.daily", "ap.mail" })
        {
            string key = ProgressKeys.Store("ja-JP", name);
            Check(ProgressKeys.Store("", name) == name && ProgressKeys.Read("", name) == name &&
                ProgressKeys.Read("ja-JP", key) == name && ProgressKeys.Read("", key) == null &&
                ProgressKeys.Read("ja-JP", name) == null && ProgressKeys.Read("ja", key) == null,
                $"client progress must preserve legacy keys and isolate {name}");
        }
        foreach (var (target, other, card) in new[]
        {
            ("felis", "sprout-valley", "felisCard"), ("sprout-valley", "felis", "sproutCard")
        })
        {
            var decide = JapaneseClient.Navigation(target)!;
            string[] selector = ["worldTitle", "mapName." + target, "mapName." + other, card];
            Check(decide(["mapSwitch", "mapName." + other], 0, false) == RegionStep.Open &&
                decide([], 1600, false) == RegionStep.Wait && decide(selector, 2000, false) == RegionStep.Pick &&
                decide(selector, 4100, false) == RegionStep.PickAbove &&
                decide(["adventureMap", "mapName." + target], 6300, false) == RegionStep.Confirmed,
                "cross-region navigation must reobserve the destination");
            Check(decide(selector, 7000, false) == RegionStep.Pick, "confirmed region resets selector retries");
            decide = JapaneseClient.Navigation(target)!;
            Check(decide(["worldTitle"], 10, false) == RegionStep.Wait &&
                decide(["worldTitle"], 4510, false) == RegionStep.Review, "incomplete selector times out");
            decide = JapaneseClient.Navigation(target)!;
            Check(decide(selector, 0, false) == RegionStep.Pick && decide(selector, 2100, false) == RegionStep.PickAbove &&
                decide(selector, 4200, false) == RegionStep.Review, "no third click on a stuck selector");
        }
        var fallback = JapaneseClient.Navigation("felis")!;
        Check(fallback([], 0, true) == RegionStep.Wait && fallback([], 200, true) == RegionStep.Review &&
            JapaneseClient.Navigation("unknown") == null, "review ambiguous failures only on supported maps");
        var same = JapaneseClient.Navigation("felis")!;
        string[] active = ["mapSwitch", "mapName.felis"];
        Check(same(active, 0, false) == RegionStep.Confirmed && same(active, 1600, true) == RegionStep.Confirmed &&
            same(active, 1800, true) == RegionStep.Confirmed, "same-region failure never opens the selector");
        var retry = JapaneseClient.Navigation("felis")!;
        string[] wrong = ["mapSwitch", "mapName.sprout-valley"];
        Check(retry(wrong, 0, false) == RegionStep.Open && retry(wrong, 1700, false) == RegionStep.Open &&
            retry(wrong, 3400, false) == RegionStep.Review, "bounded switch retries");
        var config = new ChestMapPlanConfig("felis", "test", [new("plain", 1, 2),
            new("boss", 3, 4, BossName: "甲", BossLocale: "zh-CN"),
            new("native", 5, 6, BossName: "乙", BossLocale: "ja-JP")], []);
        var translated = config.TranslateBosses(name => JapaneseClient.BossName(name,
            new Dictionary<string, string> { ["甲"] = "テスト" }), JapaneseClient.Locale);
        Check(config.Teleports[1].BossName == "甲" && translated.Teleports[1] ==
            (config.Teleports[1] with { BossName = "テスト", BossLocale = "ja-JP" }) &&
            translated.Teleports[0] == config.Teleports[0] && translated.Teleports[2] == config.Teleports[2],
            "translate only Chinese boss anchors without modifying source or landing data");

        var words = new ChestWords(["F宝箱", "宝箱を開く"], "ユニ", ["霊粋×1"]);
        Check(words.IsPrompt("F 宝箱") && words.IsPrompt("宝箱を開く") && !words.IsPrompt("宝箱を開く条件"), "prompt is exact");
        var loot = words.Parse(false, [new("ユニ × 1,200", default), new("霊粋 × 1", default), new("99", default)]);
        Check(!loot.Prompt && loot.Essence && ChestAmountParser.ParseYuniAmount(loot.Amounts) == 1200,
            "read only the currency line, not unrelated digits");
        var mixed = words.Parse(true, [new("ユニ×60", default), new("ユニ×90", default)]);
        Check(!mixed.Essence && ChestAmountParser.ParseYuniAmount(mixed.Amounts) == null, "ambiguous rewards stay unknown");
    }
}
