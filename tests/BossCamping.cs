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
        Check(BossOutcome.KeepFinalFill(new(1, .008), new(1, null), 448) &&
            !BossOutcome.KeepFinalFill(new(1, .008), new(1, null), 901) &&
            !BossOutcome.KeepFinalFill(new(1, .008), new(1, .79), 200) &&
            !BossOutcome.KeepFinalFill(new(2, .008), new(1, null), 200),
            "a brief unreadable final pip preserves the last sliver, never a refill or phase change");
        Check(BossOutcome.KeepFinalFill(new(1, .64), new(1, null), 600) &&
            BossOutcome.KeepFinalFill(new(0, .38), new(0, null), 600) &&
            !BossOutcome.MayReview(1, .64, true, true, false, 3000) &&
            BossOutcome.MayReview(1, .64, true, true, false, 3000, true),
            "burst damage can end a measured final bar after a brief gap and failed lock check");
        var strip = new BossReading(0, .1);
        Check(BossOutcome.Continues(strip, true, true) && !BossOutcome.Continues(strip, true, false) &&
            !BossOutcome.Continues(strip, false, true) && !BossOutcome.Continues(new(1, null), true, true),
            "only an engaged locked single bar can bridge a short generic contour");
        Check(!BossOutcome.SearchAgain(1599, 50000) && BossOutcome.SearchAgain(1672, 50000) &&
            BossOutcome.SearchAgain(9999, 1) && !BossOutcome.SearchAgain(10000, 50000) &&
            !BossOutcome.SearchAgain(1672, 0), "boss reacquisition stays within the target and fight deadlines");
        var contact = new BossContact();
        var low = new BossReading(1, .195);
        Check(!contact.CanResume(1000, low), "a visible boss cannot start a fight from an empty contact");
        contact.Observe(1000, low, false);
        Check(contact.CanResume(1195, low) && contact.CanResume(2599, new(1, .161)) &&
            !contact.CanResume(1195, strip) && !contact.CanResume(1195, new(1, null)) &&
            !contact.CanResume(1195, new(1, 0)) && !contact.CanResume(1195, null),
            "a brief overlay at 19.5 percent allows a fresh positive pip bar to continue combat");
        contact.Observe(1000, low, true);
        contact.Observe(2100, new(1, null), true);
        Check(contact.CanResume(2200, strip) && !contact.CanResume(2600, low) && !contact.CanResume(999, low),
            "only the same recent lock carries a zero-pip strip and unreadable HP cannot extend it");
        Check(contact.BridgePips(2609, new(1, null), false) && !contact.BridgePips(5000, new(1, null), false) &&
            contact.BridgePips(5100, new(1, null), true) && !contact.BridgePips(2609, null, true) &&
            !contact.BridgePips(2609, new(1, 0), true) && !new BossContact().BridgePips(2609, new(1, null), true) &&
            !BossOutcome.MayReview(1, null, true, true, false, 3200, true),
            "unreadable pips bridge a fought boss without starting a fight or proving a kill");
        contact.WaitForSkill(2000);
        contact.WaitForSkill(3200);
        Check(contact.CanResume(3400, strip), "a known ultimate animation preserves an active encounter");
        contact.WaitForSkill(5000);
        Check(!contact.CanResume(5100, low), "a skill wait cannot reactivate an expired contact");
        contact.Observe(5200, low, false);
        Check(!contact.CanResume(5300, strip), "a new encounter cannot inherit a previous lock");
        var mixedFight = new BattlePlan(new Job("farm"), mixed: true);
        Check(mixedFight.FightLimitMs(true) == 300000 && mixedFight.FightLimitMs(false) == 90000 &&
            new BattlePlan(new Job("farm", FightSeconds: 47)).FightLimitMs(true) == 47000 &&
            new BattlePlan(new Job("farm", FightSeconds: 450), mixed: true).FightLimitMs(true) == 450000,
            "only mixed normal combat with a bound boss extends the default budget");
        Check(BossOutcome.MayReview(0, .25, true, true, false, 1600) &&
            !BossOutcome.MayReview(0, null, true, true, false, 3200, true),
            "no pips is valid for a single bar but never evidence of zero health");
        var phase = new BossPhase();
        var flicker = new BossReading(2, .195);
        phase.ObserveStation(null, low);
        phase.ObserveStation(low, flicker);
        Check(phase.AwaitingRefill && !phase.ObserveStation(flicker, low) && !phase.AwaitingRefill,
            "an isolated extra pip at identical fill does not invent a phase change");
        phase.ObserveStation(low, flicker);
        phase.ObserveStation(flicker, flicker);
        phase.ObserveStation(flicker, low);
        Check(phase.AwaitingRefill && phase.ObserveStation(low, new(1, .99)),
            "consecutive multi-bar readings require a refill");
        phase.ObserveStation(low, flicker);
        phase.ObserveStation(null, low);
        Check(phase.AwaitingRefill, "a missing observation cannot resolve a possible extra pip");
        phase = default;
        phase.ObserveStation(low, flicker);
        phase.ObserveStation(flicker, new(1, .16));
        Check(phase.AwaitingRefill, "a different fill cannot erase a multi-bar sighting");
        phase = default;
        phase.Observe(3, .01);
        phase.Observe(2, 1);
        phase.Observe(2, .04);
        phase.Observe(0, .02);
        phase.Observe(1, .01);
        Check(phase.AwaitingRefill, "losing pips on an old sliver does not prove a new final bar");
        phase.Observe(1, .98);
        Check(!phase.AwaitingRefill, "a visible final refill resolves a three-bar transition");
        phase.Observe(2, .66);
        phase.Observe(0, .62);
        Check(phase.AwaitingRefill, "a pip dropout on a healthy bar is not a refill");
        phase.Observe(1, .67);
        Check(phase.AwaitingRefill, "a few extra fill columns cannot confirm a new bar");
        phase.Observe(2, null);
        phase.Observe(1, .63);
        Check(phase.AwaitingRefill, "pip-only observations preserve the previous measurable bar");
        phase.Observe(2, .03);
        phase.Observe(2, null);
        phase.Observe(0, .95);
        Check(!phase.AwaitingRefill, "a clear refill can be recognized without a final pip");
        phase.Observe(2, null);
        phase.Observe(1, .29);
        Check(phase.AwaitingRefill, "a new ambiguous multi-bar reading still requires a refill");
        Check(strip.MatchesFill(651, 97, 62) && strip.MatchesFill(653, 94, 59) &&
            !strip.MatchesFill(651, 167, 62) && !strip.MatchesFill(832, 97, 62) &&
            !strip.MatchesFill(651, 97, 29) && !new BossReading(1, null).MatchesFill(651, 97, 62),
            "only the matching native top fill is fixed, including a short bar with no remaining pips");
        var opening = new BossOpening();
        opening.Read(1000, new(1, 1), true, false, false);
        opening.Missing(1100, false);
        Check(!opening.Hit, "a lock followed by empty space cannot establish combat");
        opening.Missing(1200, true);
        Check(opening.Hit, "a combo can arrive after the only full bar");
        opening.Read(1250, new(1, null), false, true, false);
        Check(opening.Hit, "a fading star on the same opening panel does not erase a visible hit");
        opening.Read(1300, new(1, null), true, false, true);
        Check(!opening.Hit, "a pip alone never identifies a boss opening");
        opening.Read(1400, new(2, 1), true, true, true);
        Check(!opening.Hit, "an extra bar vetoes a burst");
        opening.Read(1500, new(0, null), false, true, true);
        Check(!opening.Hit, "a panel without a lock cannot start an opening");
        opening.Read(1550, new(1, 1), true, false, true);
        opening.Read(2700, new(1, 1), true, false, false);
        opening.Read(2800, new(1, 1), true, false, false);
        Check(!opening.Hit, "a surviving boss cannot extend its first hit by remaining locked");
        opening = default;
        opening.Read(3000, new(0, null), true, true, false);
        opening.Missing(4201, true);
        Check(!opening.Hit, "an unrelated late combo cannot rescue an old panel");
        Check(!BossOutcome.MayReview(0, null, true, true, false, 3000, false, true) &&
            !BossOutcome.MayReview(0, null, true, true, false, 2999, true, true) &&
            !BossOutcome.MayReview(0, null, true, true, true, 3200, true, true) &&
            BossOutcome.MayReview(0, null, true, true, false, 3000, true, true),
            "a locked panel hit requires a fresh post-combat lock check and three clear seconds");
        var evidence = new ShinyBossEvidence();
        foreach (double? hp in new double?[] { 1, .8, null })
        {
            evidence = default;
            evidence.Read(1000, 0, hp, false, true, panel: hp == null, opening: true);
            evidence.Missing(1100, false, false, true);
            Check(evidence.Pending, "an opening combo can follow the locked panel");
            for (int t = 1200; t <= 5800; t += 100) evidence.Missing(t, false, false, false);
            Check(evidence.WaitForClear && !evidence.Confirmed(5800, 3, false), "a burst waits for three seconds after the combo hold");
            evidence.Missing(5900, false, false, false);
            Check(evidence.Confirmed(5900, 3, false) && !evidence.Confirmed(5900, 2, false) &&
                !evidence.Confirmed(5900, 3, true), "only the final clean S probe can confirm a burst");
        }
        evidence = default;
        evidence.Read(1000, 1, 1, true, true);
        evidence.Missing(1100, false, false, false);
        Check(!evidence.Pending, "full health loss without a hit is not an S kill");
        evidence.Read(1300, 1, .74, true, true, true);
        evidence.Missing(1400, false, false, true);
        Check(!evidence.Pending, "a mid-fight transition cannot borrow the one-hit opening");
        evidence.Read(1450, 1, 1, true, true, false, opening: true);
        evidence.Read(1470, 1, null, false, false, true, panel: true, opening: true);
        Check(evidence.Burst, "lock and combo can straddle one opening panel");
        evidence.Read(1490, 1, 1, true, true, true);
        Check(!evidence.Pending, "a surviving bar outside the opening cancels the burst");
        evidence.Read(1500, 1, 1, true, true, true, opening: true);
        evidence.BreakObservation();
        Check(!evidence.Pending, "a HUD interruption invalidates the opening");
        evidence = default;
        evidence.BreakObservation(new BossReading(2, .67));
        evidence.BreakObservation();
        evidence.Read(10, 1, .66, true, true);
        evidence.Read(20, 1, .07, true, true);
        Check(!evidence.Pending, "S keeps a multi-bar sighting across an add or an opening retry");
        evidence.BreakObservation(new BossReading(1, .98));
        evidence.Read(30, 1, .06, false, true);
        Check(!evidence.Pending, "a refill during search does not start combat");
        evidence.Read(40, 1, .05, true, true);
        Check(evidence.Pending, "the refilled bar can later be confirmed by a new locked fight");
        evidence = default;
        evidence.Read(100, 2, .04, true, true);
        evidence.BreakObservation();
        evidence.Read(200, 0, .01, true, true);
        Check(!evidence.Pending, "a HUD gap cannot turn an obscured second pip into a single-bar finish");
        evidence.Read(300, 1, .98, true, true);
        evidence.Read(400, 1, .09, false, true);
        Check(evidence.Pending, "a refilled last bar can fall to a sliver");
        evidence.BreakObservation();
        Check(!evidence.Pending, "a HUD gap discards an unconfirmed terminal reading");
        evidence.Read(440, 1, .08, false, true);
        Check(!evidence.Pending, "combat cannot be borrowed from before a HUD gap");
        evidence.Read(470, 1, .08, true, true);
        Check(evidence.Pending, "a new locked fight can confirm its own final segment");
        evidence.Read(500, 1, null, true, true);
        Check(!evidence.Pending, "a remaining pip without readable HP blocks the earlier candidate");
        foreach (var (dots, health, fighting, locked) in new[] {
            (2, .01, true, true), (1, .26, true, true), (1, .01, false, true), (1, .01, true, false) })
        {
            evidence = default;
            evidence.Read(1000, dots, health, fighting, locked);
            Check(!evidence.Pending, "S only keeps a locked terminal bar in combat");
        }
        evidence.Read(1000, 1, .25, true, true);
        for (int t = 1100; t <= 2600; t += 100) evidence.Missing(t, false, false, false);
        Check(!evidence.Confirmed(2600, 3, false), "1.5 s of clean evidence is insufficient");
        evidence.Missing(2700, false, false, false);
        Check(evidence.Confirmed(2700, 3, false) && !evidence.Confirmed(2701, 3, false) &&
            !evidence.Confirmed(2700, 2, false) && !evidence.Confirmed(2700, 3, true),
            "S needs a current sample, full residual checks and no new lock");
        evidence.Read(2800, 1, .83, true, true);
        Check(!evidence.Pending, "a bar refill cancels the old terminal reading");
        evidence.Read(3000, 1, .05, true, true);
        evidence.Missing(4201, false, false, false);
        Check(!evidence.Pending, "missing observations cannot confirm a boss");
        evidence.Read(5000, 0, .05, true, true);
        for (int t = 5100; t <= 10300; t += 100)
            evidence.Missing(t, false, false, t == 6000);
        Check(evidence.Confirmed(10300, 3, false), "a brief combo can decay within the existing residual window");
        evidence.Missing(10400, false, false, false);
        Check(!evidence.Pending, "an expired check never creates a late S kill");
        evidence.Read(11000, 0, .1, true, true);
        evidence.Missing(11200, false, true, false);
        evidence.Missing(11400, false, false, false);
        Check(evidence.Pending && !evidence.Confirmed(11400, 3, false), "a fading star contributes no clear time");
        evidence.Missing(11600, false, true, false);
        Check(!evidence.Pending, "a new lock cancels the earlier boss observation");
        evidence.Read(12000, 0, .45, true, true);
        evidence.Read(12200, 0, .12, false, true);
        evidence.Read(12400, 0, .04, false, true);
        Check(evidence.Pending, "a continuously locked shrinking strip can outlive the generic combat contour");
        evidence.Read(12600, 0, .24, false, true);
        Check(!evidence.Pending, "a refill cannot borrow prior combat");
        evidence.Read(13000, 1, .48, true, true);
        evidence.Read(13200, 0, .10, false, true);
        Check(!evidence.Pending, "a new pip count requires its own combat evidence");
        evidence.Read(14000, 0, .38, true, true);
        evidence.Missing(14200, false, false, false);
        evidence.Read(14400, 0, .06, false, true);
        Check(!evidence.Pending, "a missing sample breaks the borrowed combat chain");
        evidence.Read(15000, 0, .38, true, true);
        evidence.Read(16201, 0, .06, false, true);
        Check(!evidence.Pending, "a long gap also breaks the chain without an explicit missing sample");
        Check(PartyEvidence.LiveCombatHud(false, true, false, 2) &&
            !PartyEvidence.LiveCombatHud(true, true, false, 0) &&
            !PartyEvidence.LiveCombatHud(false, false, false, 2) &&
            !PartyEvidence.LiveCombatHud(true, true, true, 2), "combat HUD can override a near-empty HP pause only");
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
        party.SuspectWipe(.8, 0, .4);
        Check(!party.ConfirmPartial(1, 1, 1000) && party.CheckingPartial &&
            !party.ConfirmPartial(1, 1, 1400) && !party.ConfirmPartial(1, 2, 1319),
            "a static reading or a short flicker cannot start healing");
        party.SuspectWipe(.8, .5, 0);
        Check(!party.ConfirmPartial(1, 3, 1320) && !party.ConfirmPartial(1, 4, 1639) &&
            party.ConfirmPartial(1, 5, 1640) && party.Fallen == 4 && !party.CheckingPartial,
            "changing casualties restarts the 320 ms check for the same slots");
        party.ConfirmPartial(1, 6, 1700);
        party.CancelPartial();
        Check(!party.ConfirmPartial(1, 7, 2100) && !party.ConfirmPartial(2, 8, 2450) && !party.CheckingPartial,
            "station exit, hidden HUD or a higher threshold cancels a pending check");
        party.SuspectWipe(0, .5, 0);
        party.ConfirmPartial(2, 9, 2800);
        Check(party.SuspectWipe(0, 0, 0) && !party.ConfirmPartial(2, 10, 3200) && !party.CheckingPartial,
            "a full wipe during the check supersedes partial healing");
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
