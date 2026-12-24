using System.Text.Json;
using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void TextAndPacks()
    {
        string[] ok = ["领取", "Claim"];
        string[] stop = ["已领取", "已完成", "claimed", "disabled"];
        Check(TextMatch.Accepts("领 取", ok, stop, true), "whitespace");
        Check(!TextMatch.Accepts("已 领 取", ok, stop), "negative before substring");
        Check(!TextMatch.Accepts("CLAIMED", ok, stop), "case insensitive veto");
        Check(!TextMatch.Accepts("Claim now", ok, stop, true), "no inexact click");
        Check(TextMatch.Accepts("CLAIM", ok, stop, true), "exact");
        Check(!TextMatch.Accepts("", ok, stop), "empty OCR");
        Check(!TextMatch.Accepts("Claim disabled", ok, stop), "disabled");

        Check(HatchCard.Blocked(["幻", " 彩"], ["幻彩"]), "hatch veto across words");
        Check(HatchCard.Blocked(["普通", "幻彩的星结卡", "确认"], ["幻彩"]), "hatch veto anywhere in dialog");
        Check(!HatchCard.Blocked(["消耗", "·1", "确认"], ["幻彩"]), "hatch tolerates partial prompt");
        var card = new HatchCard();
        Check(card.Observe(100, 1, true) == HatchCard.Decision.Wait && card.Observe(1099, 2, false) == HatchCard.Decision.Wait, "hatch requires one second");
        Check(card.Observe(1100, 2, true) == HatchCard.Decision.Wait && card.Observe(1100, 3, true) == HatchCard.Decision.Allow && card.Matches == 2, "hatch ignores duplicate frames and allows two hits");
        card.Reset();
        Check(card.Observe(9000, 4, true) == HatchCard.Decision.Wait && card.Samples == 1 && card.Matches == 1, "hatch prompt restarts watch");
        card.Observe(9200, 5, false);
        card.Observe(9400, 6, true);
        card.Observe(9600, 7, false);
        Check(card.Observe(9800, 8, true) == HatchCard.Decision.Stop, "hatch stops early on third nonconsecutive hit");
        card.Reset();
        card.Observe(0, 10, true);
        card.Observe(500, 11, true);
        Check(card.Observe(1000, 12, true) == HatchCard.Decision.Stop, "hatch third hit takes priority at deadline");

        string[] bad = ["../x.json", "routes/../out.png", "CON.json", "/abs.json", "x.sh", "x.dll",
            "C:\\note.json", "no.ext", "a/b.png.exe", "dir\\evil.png", "routes/COM2.jpg", "nested//x.json"];
        foreach (var member in bad) Check(!PackFiles.ValidPath(member), "reject " + member);
        Check(PackFiles.ValidPath("routes/new-journey.json"), "content path");
        string hash = new('a', 64);
        var spec = new PackManifest("org.route", "1.1.2", "Path", "Author", "route", "test",
            "0.1.0", "map", new() { ["routes/new.json"] = hash });
        var host = new Version(0, 1, 0);
        PackFiles.Validate(spec, "test", host, "zh-CN");
        void Reject(PackManifest wrong)
        {
            try { PackFiles.Validate(wrong, "test", host, "zh-CN"); }
            catch (DataError) { _passed++; return; }
            throw new InvalidOperationException(wrong.Id);
        }
        Reject(spec with { Locale = "ja-JP" });
        Reject(spec with { Locale = "zh-TW" });
        PackFiles.Validate(spec with { Locale = "zh-TW" }, "test", host, "zh-CN", "zh-TW");
        PackFiles.Validate(spec with { MaxHost = "0.1.0" }, "test", new Version(0,1,0,0), "zh-CN");
        Reject(spec with { MinHost = "0.2.0" });
        Reject(spec with { MaxHost = "0.0.9" });
        Reject(spec with { Game = "other" });
        Reject(spec with { Type = "script" });
        Reject(spec with { Files = new() { ["routes/task.json"] = "no digest" } });
        Reject(spec with { Files = new() { ["routes/one.json"] = hash, ["routes/ONE.json"] = hash } });
        Reject(spec with { Files = new() { ["visual/common/file.png"] = hash } });

        var legacy = spec with { Id = "Old.Pack", Type = "playlist", Files = new() { ["playlist.json"] = hash } };
        PackFiles.Validate(legacy, "test", host, "zh-CN");
        PackFiles.ValidateState(legacy, ["egg"], []);
        Check(!JsonSerializer.SerializeToElement(legacy, JsonFile.Options).TryGetProperty("stateVersions", out _),
            "re-importing an old manifest must not add a state field to its digest");
        var stateful = spec with { StateVersions = new() { ["egg"] = 2, ["patrol"] = 1 } };
        PackFiles.Validate(stateful, "test", host, "zh-CN");
        Check(JsonSerializer.SerializeToElement(stateful, JsonFile.Options).GetProperty("stateVersions").GetProperty("egg").GetInt32() == 2,
            "manifest preserves per-tool state formats on export");
        Reject(stateful with { Id = legacy.Id });
        Reject(stateful with { StateVersions = new() { ["Egg"] = 2 } });
        Reject(stateful with { StateVersions = new() { ["../egg"] = 2 } });
        Reject(stateful with { StateVersions = new() { ["egg"] = 0 } });
        string[] tools = ["egg", "patrol"];
        PackFiles.ValidateState(stateful, tools, []);
        PackFiles.ValidateState(stateful, tools, [("egg", 2), ("patrol", 1), ("egg", 2)]);
        void RejectState(PackManifest target, (string, int)[] stored, string key = "pack.stateIncompatible")
        {
            try { PackFiles.ValidateState(target, tools, stored); }
            catch (DataError error) when (error.Key == key) { _passed++; return; }
            throw new InvalidOperationException(key);
        }
        RejectState(spec with { StateVersions = new() { ["unknown"] = 1 } }, [], "pack.stateDeclaration");
        RejectState(spec, [("egg", 1)]);
        RejectState(stateful, [("egg", 2), ("egg", 1)]);
        RejectState(stateful, [("egg", 3)]);
    }
}
