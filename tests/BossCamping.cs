using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;
using Apap.Plugins.Farm;
using System.Text.Json;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void BossCamping()
    {
        var party = new PartyEvidence();
        party.SuspectWipe(.03,0,0);
        Check(!party.Alive, "unknown team health cannot confirm a kill");
        party.SuspectWipe(0, .65, 0);
        Check(party.Alive && !party.Partial(1), "solo empty slots are not casualties");
        party.SuspectWipe(0, .7, .4);
        party.SuspectWipe(0, .03, .4);
        Check(!party.Partial(0) && party.Partial(1) && !party.Partial(2), "duo partial threshold");
        Check(!PartyEvidence.RecoveredSlots(party.Fallen,.8,0,.9), "living slot cannot prove recovery");
        party.SuspectWipe(.8, .7, .4);
        party.SuspectWipe(.01, .02, .5);
        Check(party.Partial(2) && !PartyEvidence.RecoveredSlots(party.Fallen,.7,.2,.4), "two fallen require both recovered");
        Check(PartyEvidence.RecoveredSlots(party.Fallen,.7,.21,.4), "same slots recovered");
        Check(party.SuspectWipe(0,0,0) && !party.Partial(1), "wipe precedes partial recovery");
        var start = new WorldPoint(150,150);
        var line = new Route("r","r","m","1",1,[new(150,150,Teleport:start)]);
        Check(line.HealingPin(null) == start, "ordinary start pin");
        var special = line.Points[0] with { BossName = "boss" };
        Check((line with { Points = [special] }).HealingPin(null) == null, "boss cannot be used to heal");
        Check((line with { Points = [new(100,100),line.Points[0]] }).HealingPin(null) == null, "manual start");
        Check((line with { Points = [special,new(70,70,Teleport:new(70,70)),new(90,90,Teleport:new(90,90))] })
            .HealingPin(new(75,75)) == new WorldPoint(70,70), "nearest route pin excluding boss");
        var area = JsonSerializer.Deserialize<FarmStation>("""{"seconds":30,"soft":12,"hard":24}""", JsonSerializerOptions.Web)!;
        Check(area is { BossCampKills: 5, BossDailyLimit: 5, BossRespawnS: 60 }, "old station defaults");
        var center = new WorldPoint(100, 100);
        foreach (var invalid in new[] { area with { BossCampKills = 0 }, area with { BossCampKills = 21 },
            area with { BossDailyLimit = -1 }, area with { BossDailyLimit = 51 }, area with { BossRespawnS = 4.99 },
            area with { BossRespawnS = double.NaN }, area with { BossRespawnS = 600.1 } })
        {
            try { invalid.Check(new(), center); Check(false, "invalid camp accepted"); }
            catch (DataError err) { Check(err.Key == "farm.badCamp", "invalid camp message"); }
        }

        var site = new WorldPoint(110, 100);
        Check(area.AtBoss(center, center, site, [site]), "correct site");
        Check(!area.AtBoss(center, center, site, [site,new(102,100)]), "nearer site wins");
        Check(!area.AtBoss(center, new(125,100), site, [site]), "hard boundary overrides nearest");
        var camp = new BossCamp(new(100,100,Station:area), site, "a", 1);
        Check(camp.ReturnPoint().Position == site, "return within fences");
        Check(camp.Done(5) && !camp.Done(4), "daily limit precedes stay");
        camp.ResumeWait(90000, 10000);
        Check(camp.ObserveAfter == 100000 && camp.Due == 140000, "resume remaining wait and early detection");
        Check(!camp.Expired(149999) && camp.Expired(150000), "ten second grace period");
        camp.ResumeWait(90000, 60000);
        Check(!camp.Waiting && !camp.Expired(150000), "expired cooldown cannot restart");

        var fast = area with { BossCampKills = 1, BossDailyLimit = 0, BossRespawnS = 5.2 };
        fast.Check(new(), center);
        var limited = new BossCamp(new(100,100,Station:fast), new(114,100), "b", 2);
        Check(limited.ReturnPoint().Position == center, "outside soft boundary return to center");
        Check(!limited.Done(100), "zero daily limit");
        limited.Kills = 1;
        Check(limited.Done(0), "stay target survives local midnight");
        limited.ResumeWait(90000, 0);
        Check(limited.ObserveAfter == 92600 && limited.Due == 95200, "fractional short cooldown");
        var polygon = area with { Outer = [new(96,96), new(104,96), new(104,104), new(96,104)] };
        Check(new BossCamp(new(100,100,Station:polygon), site, "c", 3).ReturnPoint().Position == center,
            "hard polygon overrides circular soft zone");
    }
}
