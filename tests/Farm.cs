using Apap.Games.AzurPromilia.Farm;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Base;
using Apap.Plugins.Farm;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void CheckCombatTiming()
    {
        var timing = new CombatTiming();
        Check(timing.CanAttack(0, 0) && timing.CanMove(0), "no wait without a preceding action");
        timing.Step(1342, -1);
        Check(timing.Moved && timing.Strafed && timing.ReachedCentre(900) && !timing.CanAttack(1300, 1341) &&
            !timing.CanAttack(1342, 1435) && !timing.CanAttack(1341, 1550) &&
            timing.CanAttack(1342, 1492), "a 93 ms gap or a mid-step picture cannot authorize the next shot");
        timing.Attack(1492, new("attack", 45));
        Check(!timing.Moved && timing.CanAttack(1600, 1640) && !timing.CanMove(1696) && timing.CanMove(1697),
            "a basic attack delays movement only and leaves a stationary follow-up free");
        timing.Step(2229, 1);
        timing.Released(2091);
        Check(timing.Strafed && !timing.CanAttack(2092, 2201) && timing.CanAttack(2092, 2241),
            "early release counts from the stop without losing the attack after a strafe");
        timing.Attack(2300, new("hold", 2000));
        Check(!timing.CanMove(4300) && !timing.CanMove(4459) && timing.CanMove(4460),
            "charge duration and release gap both precede walking");
        timing.Step(4800, 0);
        Check(timing.Moved && !timing.ReachedCentre(960) && timing.CanMove(4800) && !timing.CanAttack(4800, 4800),
            "forward approach can continue without adding a pause between steps");
        foreach (var key in new[] { "Q", "E", "R" })
        {
            timing.Attack(5000, new(key, 100));
            timing.Attack(5140, new("attack", 45));
            Check(!timing.CanMove(5399) && timing.CanMove(5400), "a weave cannot shorten movement recovery for " + key);
        }
    }

    private static void FarmMath()
    {
        CheckWalkingDirection();
        CheckWalkingLock();
        CheckCombatTiming();
        CheckSpecialConfirmation();
        var relock = new BarRelock();
        Check(FarmGuard.SelectPull(2, 3, 0, 0) == PullSelection.Request &&
            FarmGuard.SelectPull(2, 2, 1, 300) == PullSelection.Wait &&
            FarmGuard.SelectPull(2, 0, 1, 750) == PullSelection.Wait &&
            FarmGuard.SelectPull(2, 2, 1, 900) == PullSelection.Ready, "confirm a ranged switch after its animation");
        Check(FarmGuard.SelectPull(2, 0, 1, 1200) == PullSelection.Unconfirmed &&
            FarmGuard.SelectPull(2, 3, 1, 1999) == PullSelection.Wait &&
            FarmGuard.SelectPull(2, 3, 1, 2000) == PullSelection.Request &&
            FarmGuard.SelectPull(2, 3, 2, 1200) == PullSelection.Unconfirmed &&
            FarmGuard.SelectPull(2, 2, 0, 0) == PullSelection.Ready, "never count a key request as ranged readiness");
        Check(FarmGuard.CentreTurn(960, 15) == 0 && FarmGuard.CentreTurn(1900, 15) == 280 &&
            FarmGuard.CentreTurn(10, 15) == -280, "bounded bar centring for both combat styles");
        Check(relock.Observe(100, 100, false, true, true) == LockCorrection.Wait &&
            relock.Observe(100, 250, false, true, true) == LockCorrection.Wait &&
            relock.Observe(260, 270, true, true, true) == LockCorrection.None,
            "never toggle on one missing star, repeated frame or automatic lock transfer");
        Check(relock.Observe(300, 310, false, true, true) == LockCorrection.Wait &&
            relock.Observe(400, 420, false, true, true) == LockCorrection.Turn &&
            relock.Observe(500, 530, false, true, false) == LockCorrection.Wait &&
            relock.Observe(530, 550, false, true, false) == LockCorrection.Press && relock.Awaiting &&
            relock.Observe(660, 670, true, true, false) == LockCorrection.None && !relock.Awaiting,
            "centre once and confirm the star on a fresh frame");
        Check(relock.Observe(1800, 1820, false, true, true) == LockCorrection.None &&
            relock.Observe(3600, 3610, false, false, false) == LockCorrection.None &&
            relock.Observe(3700, 3710, false, true, false) == LockCorrection.Wait &&
            relock.Observe(3800, 3820, false, true, false) == LockCorrection.Press &&
            relock.Observe(4100, 4110, false, true, false) == LockCorrection.Wait &&
            relock.Observe(4200, 4210, false, true, false) == LockCorrection.Miss,
            "no relock spam, no fixed bars, one bounded verification after a click");
        Check(FarmGuard.AfterFight(FightExit.NoTarget, 0, 1) == FollowUp.Retry &&
            FarmGuard.AfterFight(FightExit.NoTarget, 0, 2) == FollowUp.Leave &&
            FarmGuard.AfterFight(FightExit.LostTarget, 0, 1) == FollowUp.Retry,
            "S retries a miss once before the first clear, losing the target is not another miss");
        foreach (int cleared in new[] { 0, 1, 4 })
            Check(FarmGuard.AfterFight(FightExit.Leashed, cleared, 1) == FollowUp.Leave &&
                FarmGuard.AfterFight(FightExit.TimedOut, cleared, 1) == FollowUp.Leave,
                "leash and timeout end this S search even if a previous fight cleared");
        Check(FarmGuard.AfterFight(FightExit.Cleared, 1, 0) == FollowUp.Residual &&
            FarmGuard.AfterFight(FightExit.NoTarget, 1, 2) == FollowUp.Residual &&
            FarmGuard.AfterFight(FightExit.LostTarget, 1, 1) == FollowUp.Residual,
            "after a clear S checks residual locks instead of starting another full turn");
        Check(FarmGuard.SlotWidth(64, 9) == 204 && FarmGuard.SlotWidth(7, 5) == 123 &&
            FarmGuard.SlotWidth(7, 5) >= FarmGuard.CloseWidth && FarmGuard.SlotWidth(90, 4) < FarmGuard.CloseWidth &&
            FarmGuard.SlotWidth(150, 5) == 150, "red fill is not the approach distance");
        Check(FarmGuard.Strafe(1260, 120, null, false) == 0 && FarmGuard.Strafe(965, 555, null, true) == 0 &&
            FarmGuard.Strafe(30, 555, null, true) == -440 && FarmGuard.Strafe(1890, 555, null, false) == 480 &&
            FarmGuard.Strafe(1140, 555, null, true) > 0 && FarmGuard.Strafe(1140, 555, null, false) == 0,
            "centering has a horizontal dead band, separate opening tolerance and bounded left/right pulses");
        Check(FarmGuard.Strafe(1140, 555, Bar(100, 455), true) == 0 &&
            FarmGuard.Strafe(1110, 555, Bar(180, 455), true) > 0 &&
            FarmGuard.Strafe(810, 555, Bar(-180, 455), true) < 0,
            "matched slot centre overrides star offset, including the direction of the sidestep");
        Check(FarmGuard.Centred(-1, 900) && FarmGuard.Centred(-1, 1200) && !FarmGuard.Centred(-1, 865) &&
            FarmGuard.Centred(1, 1030) && FarmGuard.Centred(1, 800) && !FarmGuard.Centred(1, 1055),
            "stop a strafe inside the horizontal dead band or after crossing centre in either direction");
        Check(FarmGuard.PullStepMs(0, false, false, false, false) == 0 &&
            FarmGuard.PullStepMs(1, false, false, false, false) == 440 &&
            FarmGuard.PullStepMs(2, false, false, false, false) == 480 &&
            FarmGuard.PullStepMs(1, true, false, false, false) == 0 &&
            FarmGuard.PullStepMs(1, false, true, false, false) == 0 &&
            FarmGuard.PullStepMs(1, false, false, true, false) == 0 &&
            FarmGuard.PullStepMs(1, false, false, false, true) == 0 &&
            FarmGuard.PullStepMs(4, false, false, false, false) == 0,
            "stationary first shot and at most one step per retry, never high, circling or at a fence");
        Check(!FarmGuard.PullComplete(80, true, 0, 1000, 0, null, null) &&
            !FarmGuard.PullComplete(80, true, 1, 1239, 1240, null, null) &&
            FarmGuard.PullComplete(80, true, 1, 1240, 1240, null, null),
            "a distant bar cannot skip a ranged opener or use a frame from before its observation window");
        Check(FarmGuard.PullComplete(0, true, 1, 1400, 1240, null, null) &&
            FarmGuard.PullComplete(100, false, 0, 1000, 1240, null, null) &&
            !FarmGuard.PullComplete(null, true, 4, 2000, 1240, null, null),
            "a fresh bar stops a pull step immediately, no shot count can stand in for a bar");
        Check(!FarmGuard.PullComplete(100, true, 1, 1400, 1240, .5, Bar(0, 450)) &&
            FarmGuard.PullComplete(100, true, 1, 1400, 1240, .52, Bar(0, 450)) &&
            FarmGuard.PullComplete(112, true, 1, 1400, 1240, .5, Bar(0, 450, 112)) &&
            FarmGuard.PullComplete(100, true, 2, 1400, 1240, .5, Bar(0, 450)),
            "an existing distant bar needs damage, closer range or one more shot before handoff");
        Check(FarmGuard.Melee(true, false, 3600, false) == MeleeOpening.Approach &&
            FarmGuard.Melee(true, false, 2450, true) == MeleeOpening.Probe &&
            FarmGuard.Melee(true, true, 1900, false) == MeleeOpening.Finish &&
            FarmGuard.Melee(true, false, 280, true) == MeleeOpening.Finish &&
            FarmGuard.Melee(false, true, 180, true) == MeleeOpening.Leave,
            "melee walks before probing and saves one final hit for an orbit or the end of the approach");
        Check(FarmGuard.Melee(true, false, 590, false) == MeleeOpening.Finish &&
            FarmGuard.Melee(true, false, 591, false) == MeleeOpening.Approach,
            "leave enough time for the longest approach sidestep and a stationary final hit");
        Check(FarmGuard.HighTarget(960, 159) && !FarmGuard.HighTarget(960, 160) &&
            !FarmGuard.HighTarget(1105, 100) && !FarmGuard.HighTarget(960, 951) && !FarmGuard.HighTarget(1700, 400),
            "jump only for a high star beyond the ellipse after horizontal centering");
        Check(FarmGuard.AboveView(1105, 100) && FarmGuard.AboveView(960, 159) &&
            !FarmGuard.AboveView(960, 160) && !FarmGuard.AboveView(1800, 420) && !FarmGuard.AboveView(960, 951),
            "high stars stop forward steps even outside the narrower jump window");
        static Target Bar(int dx, int y, int total = 100) => new(960 + dx, y, 1, 1, 50, total);
        Check(Target.LockedBar([Bar(0, 563)], 960, 550) == null &&
            Target.LockedBar([Bar(3, 562)], 960, 550) == Bar(3, 562) &&
            Target.LockedBar([Bar(0, 800), Bar(6, 472)], 960, 550) == Bar(6, 472),
            "only allow 12 pixels below the star even if another bar is exactly in column");
        Check(Target.LockedBar([Bar(-3, 502, 82), Bar(3, 478, 120)], 960, 550) == Bar(3, 478, 120) &&
            Target.LockedBar([Bar(3, 478, 120), Bar(-3, 502, 82)], 960, 550) == Bar(3, 478, 120) &&
            Target.LockedBar([Bar(71, 460), Bar(-3, 499)], 960, 550) == Bar(-3, 499),
            "match the nearest column, favouring the larger complete slot on ties");
        Check(Target.LockedBar([Bar(0, 90) with { FixedBar = true }, Bar(130, 445, 114)], 960, 550) == null,
            "neither a fixed strip nor a distant column belongs to the star");
        var slot = Bar(39, 402, 162) with { Width = 0 };
        var sliver = slot with { Width = 3 };
        var tail = new LastSliver();
        tail.Remember(100, sliver, 999, 512);
        Check(!tail.TryHit(100, 999, 512, [slot]) && tail.TryHit(220, 1000, 514, [slot]) &&
            !tail.TryHit(460, 999, 512, [slot]) && tail.TryHit(520, 999, 512, [slot]) &&
            !tail.TryHit(840, 999, 512, [slot]), "two spaced stationary probes at most after a measured low bar");
        tail.Remember(100, slot, 999, 512);
        Check(!tail.Pending(200), "an unknown fill cannot authorize its own follow-up");
        tail.Remember(100, sliver with { Width = 17 }, 999, 512);
        Check(!tail.Pending(200), "no cap probe above the last tenth of the bar");
        tail.Remember(100, sliver, 999, 512);
        Check(!tail.TryHit(220, 1099, 512, [slot with { CenterX = 1099 }]) &&
            !tail.TryHit(340, 999, 512, [slot]), "a lock jump clears the old evidence even if the next slot fits");
        tail.Remember(100, sliver, 999, 512);
        Check(!tail.TryHit(220, 999, 512, [slot with { CenterY = 340 }]), "a different star-to-slot offset is not a cap");
        tail.Remember(100, sliver, 999, 512);
        Check(!tail.TryHit(220, 999, 512, [slot with { TotalWidth = 100 }]), "a different slot scale is not a cap");
        tail.Remember(100, sliver, 999, 512);
        Check(!tail.TryHit(220, 999, 512, []) && !tail.Pending(380), "a star without a track cannot extend combat");
        tail.Remember(100, sliver, 999, 512);
        Check(!tail.TryHit(951, 999, 512, [slot]), "the last measured sliver expires");
        Check(Target.LockedBar([slot], 999, 512) == slot &&
            Target.LockedBar([slot], 1050, 512) == null && Target.LockedBar([slot], 999, 750) == null &&
            Target.LockedBar([sliver], 999, 512) == sliver && Target.LockedBar([sliver], 999, 370) == null,
            "an inferred slot needs a star close to its column and below the bar");
        Check(slot.FillText == "?/162" && !FarmGuard.LowMob(999, 512, 0, 162) &&
            !FarmGuard.ShinyStep(slot, true) && !FarmGuard.ShinyStep(sliver, true) &&
            FarmGuard.Strafe(1420, 512, slot with { CenterX = 1420 }, true) == 0,
            "a slot alone is neither a measured kill candidate nor a movement target");
        Check(!FarmGuard.PullComplete(null, true, 2, 1400, 1240, .5, null) &&
            FarmGuard.PullComplete(90, true, 1, 1400, 1240, .5, slot with { TotalWidth = 90 }),
            "resume the rotation on a matching sliver after a stationary probe");
        var near = Bar(-11, 210, 252);
        var far = Bar(98, 387, 100);
        Check(FarmGuard.ShinyStep(far, false) &&
            !FarmGuard.ShinyStep(Target.LockedBar([far, near], 960, 393), false) &&
            FarmGuard.ShinyStep(near, true) && !FarmGuard.ShinyStep(null, true) &&
            !FarmGuard.ShinyStep(far with { FixedBar = true }, true),
            "S keeps its combo step but cannot close on a different bar while locked");
        Check(FarmGuard.OpeningWidth(true, true, null) == null &&
            FarmGuard.OpeningWidth(true, true, 73) == 73 &&
            FarmGuard.OpeningWidth(true, false, null) == 0 &&
            FarmGuard.OpeningWidth(false, true, null) == null && FarmGuard.OpeningWidth(false, false, null) == null,
            "a pull needs its lock even when the broad contour or another bar survives");
        Check(FarmGuard.IgnoreReleasedBar(false, null, 73, false) &&
            !FarmGuard.IgnoreReleasedBar(false, null, 123, true) &&
            FarmGuard.IgnoreReleasedBar(true, null, 123, true) &&
            !FarmGuard.IgnoreReleasedBar(true, 123, 73, true) &&
            FarmGuard.IgnoreReleasedBar(true, 73, 123, true) &&
            !FarmGuard.IgnoreReleasedBar(true, 73, 123, false),
            "a released distant bar cannot restart combat or mask a newly locked nearby mob");
        Check(FarmGuard.DistantAtEdge(true, FarmGuard.SlotWidth(71, 3)) &&
            FarmGuard.DistantAtEdge(true, 81) && !FarmGuard.DistantAtEdge(true, 82) &&
            !FarmGuard.DistantAtEdge(true, FarmGuard.SlotWidth(7, 5)) &&
            !FarmGuard.DistantAtEdge(false, 73) && !FarmGuard.DistantAtEdge(true, 0),
            "use the entire slot to release distant edge targets, never an unknown or a short red remainder");
        Check(FarmGuard.CanFollowLock(3, 860, 1000, false) &&
            !FarmGuard.CanFollowLock(2, 1000, 1000, false) && !FarmGuard.CanFollowLock(4, 859, 1000, false) &&
            !FarmGuard.CanFollowLock(4, 1000, 1000, true) && !FarmGuard.CanFollowLock(5, null, 1000, false),
            "only a recent central low bar allows early follow-up on a visible lock after three misses");
        var area = new FarmStation(0, 8, 12);
        SweepMath();
        Apap.Core.WorldPoint[][] walls = [[new(2,-1),new(2.1,-1),new(2.1,1),new(2,1)]];
        Check(area.Limit(default, new(8,0), walls) == StationLimit.Inside &&
            area.Limit(default, new(9,0), walls) == StationLimit.Soft &&
            area.Limit(default, new(13,0), walls) == StationLimit.Hard &&
            area.Limit(default, new(2,0), walls) == StationLimit.Hard, "hard exclusion takes precedence");
        Check(!area.CanStep(default, default, new(4,0), walls) &&
            area.CanStep(default, default, new(0,4), walls) &&
            !area.CanStep(default, new(0,7), new(0,9), walls), "test the entire proposed step before moving");
        var concave = area with { Inner = [new(-1,-1),new(5,-1),new(5,2),new(3,2),new(3,0),new(2,0),new(2,2),new(-1,2)] };
        Check(!concave.CanStep(default, new(0,1), new(4,1), null) &&
            concave.CanStep(default, new(0,-.5), new(4,-.5), null), "both endpoints can be inside a concave fence");
        var damage = new DamageFeedback();
        damage.Attack(0);
        Check(!damage.Missed(0, 90, 100), "first health ratio is a baseline");
        damage.Attack(1200);
        damage.Attack(2400);
        Check(!damage.Missed(3199, 180, 200) && damage.Missed(3200, 180, 200) &&
            !damage.Missed(3300, 176, 200),
            "damage ends the miss even when the bar size changes");
        Check(!damage.Missed(4300, 176, 200), "a long attack gap resets damage feedback");
        damage.Attack(7500);
        Check(!damage.Missed(7501, 176, 200), "a long wait is not a series of missed attacks");

        Check(LandingScan.Approaching(default, new(9, 0), new(12, 0), 100, 6.5) &&
            !LandingScan.Approaching(default, new(9, 0), new(12, 0), 0, 6.5), "release lead includes frame age");
        Check(!LandingScan.Approaching(default, new(9, 0), new(-20, 0), 100, 6.5) &&
            !LandingScan.Approaching(default, new(9, 0), new(0, 20), 100, 6.5) &&
            !LandingScan.Approaching(default, new(9, 0), new(20, 0), 301, 6.5) &&
            !LandingScan.Approaching(default, new(11, 0), new(30, 0), 200, 6.5), "ignore receding, lateral, stale and excessive lead");
        var stopped = new LandingScan(1000, 1000, 3, stopped: true);
        stopped.ObserveStop(default, 1020);
        Check(!stopped.TakeBrake(1100) && !stopped.Settled, "the shared controller already braked, still require rest");
        stopped.ObserveStop(default, 1250);
        Check(stopped.Settled && stopped.NextSlot(2499) == null && stopped.NextSlot(2500) == 0,
            "one fresh stop check, then the landing party scan");
        var stop = new LandingScan(0, 1000, 3);
        stop.TakeBrake(1100);
        stop.ObserveStop(default, 1150);
        stop.ObserveStop(default, 1350);
        stop.ObserveStop(new(1, 0), 1550);
        stop.ObserveStop(new(1, 0), 1550);
        Check(!stop.Settled && stop.TimedOut(3355), "pre-tap, drift and duplicate fixes cannot prove a stop");
        stop.ObserveStop(new(1.3, 0), 1750);
        Check(stop.Settled && !stop.TimedOut(3355), "bounded jitter across fresh fixes confirms braking");
        stop.Resume(4000);
        stop.ObserveStop(new(1.3, 0), 4050);
        Check(!stop.Settled && !stop.TakeBrake(4100), "resume needs fresh evidence without a second tap");
        var cruise = new LandingScan(0, 3000, 4);
        Check(!cruise.TakeBrake(3079) && cruise.NextSlot(3079) == null && cruise.TakeBrake(3100) &&
            cruise.NextSlot(3150) == null && cruise.NextSlot(3300) == 0 && !cruise.TakeBrake(3400),
            "brake once after releasing forward and finish the tap before the first switch");
        var pair = new LandingScan(0, 0, 2);
        Check(pair.TakeBrake(100) && pair.NextSlot(1500) == 0 && pair.NextSlot(3000) == 1 &&
            pair.NextSlot(4500) == 0 && pair.Complete(6000), "two slots return to the first without repeating the second");
        var landing = new LandingScan(100, 200, 3);
        Check(landing.TakeBrake(300), "brake even while the cruise switch is cooling down");
        Check(landing.NextSlot(1599) == null && landing.NextSlot(1600) == 0,
            "landing respects the last cruise switch");
        Check(landing.NextSlot(3099) == null && landing.NextSlot(5000) == 1 && landing.NextSlot(5001) == null,
            "late frames never bunch landing switches");
        landing.Resume(9000);
        Check(landing.NextSlot(10499) == null && landing.NextSlot(10500) == 2 && landing.NextSlot(12000) == 0,
            "resume keeps the slot sequence and restores an observation interval");
        Check(!landing.Complete(13499) && landing.Complete(13500) && landing.NextSlot(15000) == null,
            "observe the last slot before dismounting and never cycle twice");
        var delayed = new LandingScan(0, 0, 3, stopped: true);
        Check(delayed.NextSlot(1500, 2) == 0, "default S still begins on the first party key");
        delayed.Requested(1500, 2, 1);
        Check(delayed.Observe(2700, 2) == ChangeResult.Missed && delayed.NextSlot(3000, 2) == null &&
            delayed.NextSlot(3500, 2) == 0, "a visible miss delays a single retry to two seconds");
        delayed.Requested(3500, 2, 1);
        Check(delayed.Observe(4700, 2) == ChangeResult.Missed && delayed.NextSlot(5000, 2) == 1 &&
            delayed.NextSlot(6500, 2) == 2, "failed retry cannot trap S at the same party slot");
        delayed.Requested(6500, 2, 3);
        Check(delayed.Observe(7700, 2) == ChangeResult.Missed && delayed.NextSlot(8500, 3) == 0,
            "a late change cancels the retry without restarting the whole party scan");
        Check(!FarmGuard.LaunchFix(1100, 999, 1000) && FarmGuard.LaunchFix(1500, 1000, 1000) &&
            !FarmGuard.LaunchFix(1501, 1000, 1000) && !FarmGuard.LaunchFix(1000, 1001, 1000),
            "launch requires a recent position from this mount attempt, never the previous leg");
        var settle = new LandingSettle();
        Check(!settle.Ready(0, true) && !settle.Ready(100, false) && !settle.Ready(2599, false) &&
            settle.Ready(2600, false), "Opening waits 2.5 seconds from the first unmounted observation");
        Check(!settle.Ready(2700, true) && !settle.Ready(3000, false) && !settle.Ready(5499, false),
            "Returning flight keys restart the landing delay");
        settle.Reset();
        Check(!settle.Ready(9000, false), "A pause or unavailable view cannot finish the landing delay");
        var search = new LockSearch();
        Check(FarmGuard.StarRadiusSquared(960, 555) == 0 && FarmGuard.StarRadiusSquared(1620, 555) == 1 &&
            FarmGuard.StarRadiusSquared(960, 159) > 1, "v92 edge loss uses a 660 by 395 ellipse");
        Check(FarmGuard.LowMob(960, 555, 15, 228) && FarmGuard.LowMob(1620, 555, 25, 100) &&
            !FarmGuard.LowMob(1621, 555, 15, 228) && !FarmGuard.LowMob(960, 555, 64, 204) &&
            !FarmGuard.LowMob(960, 555, 0, 0), "only a measured low slot inside the lock ellipse is eligible");
        Check(Enumerable.Range(0, 4).Select(i => FarmGuard.ProbeOffset(false, i, 3.2)).SequenceEqual([0, 140, -280, 0]) &&
            Enumerable.Range(0, 4).Select(i => FarmGuard.ProbeOffset(true, i, 3.2)).SequenceEqual([192, -384, 576, 0]),
            "nearby probes use pixels, wide probes use calibrated relative angles");
        LockAction Probe(long ms, bool star = false, bool target = false, bool exhausted = false) =>
            search.Observe(ms, star, target, exhausted);
        Check(Probe(0) == LockAction.Probe && Probe(999, target: true) == LockAction.Wait &&
            Probe(1000) == LockAction.Probe && Probe(2000) == LockAction.Probe &&
            Probe(2999) == LockAction.Wait && Probe(3000) == LockAction.Leave && search.Attempts == 3,
            "Each of three probes gets a full second; a plate alone cannot lock");
        search.Start();
        Check(Probe(0, true, true) == LockAction.Engage && search.Attempts == 0,
            "An existing lock goes directly to combat without toggling it");
        search.Start();
        Check(Probe(0) == LockAction.Probe && Probe(1000, true) == LockAction.Wait &&
            Probe(5999) == LockAction.Wait && Probe(6000, true) == LockAction.Unlock,
            "A flickering star never restarts the five-second deadline or triggers a retry");
        search.Start();
        Check(Probe(10, true) == LockAction.Wait && Probe(5010) == LockAction.Leave,
            "Never toggle an expired lock back on");
        search.Start();
        Probe(10, true);
        search.Delay(2000);
        Check(Probe(7010, true, true) == LockAction.Engage && Probe(7011, true, true, true) == LockAction.Unlock,
            "HUD gaps suspend recognition, but spot limits take precedence");
        search.Start(opening: true);
        Check(Probe(0) == LockAction.Probe && Probe(999) == LockAction.Wait &&
            Probe(1000) == LockAction.Scan && search.Attempts == 1, "One opening probe before stationary rotation");
        search.Start(opening: true);
        Check(Probe(0, true) == LockAction.Wait && Probe(4999, true) == LockAction.Wait &&
            Probe(5000, true) == LockAction.UnlockThenScan, "Release a visible lock before turning");
        search.Start(opening: true);
        Check(Probe(0, true) == LockAction.Wait && Probe(5000) == LockAction.Scan,
            "No extra middle click when the opening lock vanished");
        search.Start(opening: true);
        Check(Probe(0) == LockAction.Probe && Probe(1000, true, true) == LockAction.Engage,
            "A target at the end of the opening probe skips rotation");
        search.Start(opening: true, landingAt: 10000);
        Check(Probe(12499) == LockAction.Wait && Probe(12660) == LockAction.Probe &&
            Probe(14999) == LockAction.Wait && Probe(15000) == LockAction.Probe &&
            Probe(16999) == LockAction.Wait && Probe(17000) == LockAction.Probe &&
            Probe(17999) == LockAction.Wait && Probe(18000) == LockAction.Scan,
            "Landing retries use absolute offsets even when the first frame arrives late");
        search.Start(opening: true, landingAt: 0);
        Check(Probe(2500) == LockAction.Probe && search.CanCheckOpener(3700) && !search.CanCheckOpener(4351) &&
              Probe(5000, true) == LockAction.Wait && !search.CanCheckOpener(5100) &&
            Probe(7000) == LockAction.Wait && Probe(9000, true, true) == LockAction.Engage && search.Attempts == 1,
            "A star cancels all remaining landing probes, including a probe due this frame");
        search.Start(opening: true, landingAt: 0);
        Check(Probe(2630) == LockAction.Probe && !search.CanCheckOpener(4500) &&
            Probe(5000) == LockAction.Probe && search.CanCheckOpener(5100) && !search.CanCheckOpener(6351) &&
            Probe(7000) == LockAction.Probe && !search.CanCheckOpener(7100),
            "a two-second opener retry fits after probe two without moving any landing probe");
        search.Start(opening: true);
        Check(Probe(0) == LockAction.Probe && !search.CanCheckOpener(100) && Probe(1000) == LockAction.Scan,
            "a walking S entry does not delay its scan to recheck the opener");
        search.Start();
        Check(Probe(0) == LockAction.Probe && !search.CanCheckOpener(100),
            "residual searches never request a party switch");
        search.Start(opening: true, landingAt: 0);
        Probe(2500);
        search.Delay(3000);
        Check(Probe(7999) == LockAction.Wait && Probe(8000) == LockAction.Probe &&
            Probe(9999) == LockAction.Wait && Probe(10000) == LockAction.Probe,
            "Interrupted observation shifts both remaining probes");
        var gap = new CombatGap();
        Check(!gap.Expired(100) && !gap.Expired(1874) && gap.Reset(3000) == 2900,
            "a 1774 ms cinematic must not exhaust the combat observation budget");
        Check(!gap.Active && !gap.Expired(8000) && !gap.Expired(13999) && gap.Expired(14000),
            "a continuous six-second loss requires review");
        gap.Restart();
        Check(!gap.Expired(90000) && gap.MissingMs(90000) == 0, "resume starts a fresh observation window");
        for (int i = 0; i < 3; i++)
        {
            long start = 90000 + i * 6000;
            Check(!gap.Expired(start) && !gap.Expired(start + 5000) && gap.Reset(start + 5000) == 5000,
                "normal animations credit only the current missing interval");
        }
        Check(!gap.Expired(108000) && !gap.Expired(112999) && gap.Expired(113000),
            "short HUD recoveries cannot extend combat indefinitely");
        gap.Restart();
        Check(!gap.Active && gap.MissingMs(200000) == 0, "a new encounter does not inherit previous losses");
        Check(FarmGuard.Target(false, true, 8, 1199) == TargetState.Wait &&
            FarmGuard.Target(false, true, 8, 1200) == TargetState.Rescan,
            "lingering combo without a visible target requires a scan, not a kill or a chase");
        Check(FarmGuard.Target(false, false, 2, 2000) == TargetState.Wait &&
            FarmGuard.Target(false, false, 4, 1599) == TargetState.Wait &&
            FarmGuard.Target(false, false, 4, 1600) == TargetState.Clear &&
            FarmGuard.Target(true, false, 4, 1600) == TargetState.Visible,
            "clear requires sustained absence over different observations and a returning bar wins");
        Check(!FarmGuard.Cast(false, 20000, 8000) && !FarmGuard.Cast(null, 7999, 8000) &&
            FarmGuard.Cast(null, 8000, 8000) && !FarmGuard.Cast(true, 650, 8000) && FarmGuard.Cast(true, 1200, 8000),
            "a dark skill stays blocked, an unreadable one has a bounded fallback and a lit ring is debounced");
        Check(Enumerable.Range(1, 30).Count(n => FarmGuard.Nudge(n, n * 50, false, false, true, n * 50 + 50)) == 1 &&
            !FarmGuard.Nudge(8, 1800, false, false, true, 1800) && !FarmGuard.Nudge(8, 900, true, false, true, 1000) &&
            !FarmGuard.Nudge(8, 900, false, true, true, 1000), "only one short nudge before prolonged loss, never in map or combat");
        Check(!FarmGuard.Nudge(8, 400, false, false, false, 500) && !FarmGuard.Nudge(8, 400, false, false, true, 2000),
            "a nudge requires prior forward motion and a recent measured fix");
        foreach (int index in new[] { 1, 2 })
        {
            var first = RecoveryLadder.Flight(3, FarmGuard.Left(index, 3, 3)).Moves[1];
            var retry = RecoveryLadder.Flight(4, FarmGuard.Left(index, 4, 3)).Moves[1];
            Check(first.Left == (index == 2) && retry.Left != first.Left, "flight tries the original side then its opposite");
            var ground = RecoveryLadder.Ground(StuckSeverity.Moderate, FarmGuard.Left(index, 2, 2)).Moves;
            Check(ground[0].Kind == RecoveryMoveKind.Back && ground[1].Left == first.Left &&
                ground[1].Left != RecoveryLadder.Ground(StuckSeverity.Severe, FarmGuard.Left(index, 3, 2)).Moves[1].Left,
                "back off, then vary ground escape direction on successive blockages");
        }
        var settings = new FarmSettings();
        var steering = new FarmSteering(settings);
        var straight = steering.Compute(new(0, 0), new(0, -100), 0, 0.055, 12.5);
        Check(straight.MouseDx == 0 && straight.Forward && straight.BearingDeg == 0, "no turn when aimed");
        var turn = steering.Compute(new(0, 0), new(100, 0), 0, 0.055, 12.5);
        Check(turn.MouseDx == 450 && !turn.Forward && turn.YawErrorDeg == 90, "a turn is capped and forward waits");
        // A fresh approach: the derivative term has no history yet.
        steering.Reset();
        Check(steering.Compute(new(0, 0), new(60, -40), 0, 0.055, 12.5) is { Forward: true, MouseDx: 450 }, "forward inside the gate");
        Check(steering.Compute(new(0, 0), new(100, 0), 88, 0.055, 12.5) is { MouseDx: 0, Forward: true }, "deadband skips tiny turns");
        // North is zero: an error of two degrees across the wrap is still inside the deadband.
        Check(steering.Compute(new(0, 0), new(-10, -100), 356.5, 0.055, 12.5).MouseDx == 0, "bearing wraps at north");
        steering.Reset();
        steering.Compute(new(0, 0), new(100, 0), 70, 0.055, 12.5);
        Check(steering.Compute(new(0, 0), new(100, 0), 80, 0.055, 12.5).MouseDx < 0, "a shrinking error brakes the turn");

        SteeringCommand Fly(double yaw, double camera, long now) =>
            steering.Fly(new(0, 0), new(100, 0), yaw, camera, now, 12.5);
        Check(Fly(70, 70, 0).MouseDx > 0 && Fly(80, 80, 55).MouseDx == 0,
            "flight waits for camera response instead of braking in reverse");
        Check(Fly(80, 80, 200).MouseDx is > 0 and < 100, "flight shrinks the next correction");
        Check(Fly(80, 92, 400).MouseDx == 0 && Fly(80, 88, 420).MouseDx == 0,
            "lagging motion cannot turn past a camera already on target");
        Check(Fly(100, 101, 450).MouseDx < 0, "flight can turn left after a confirmed crossing");
        steering.Reset();
        Check(Fly(271, 269, 460).MouseDx != 0, "opposite headings straddling 180 still turn");

        var smoother = new AngleSmoother();
        Close(smoother.Update(350), 350, "first sample passes through");
        Check(smoother.Update(10) is > 358 and < 360, "smoothing averages across north");
        smoother.Reset();
        Close(smoother.Update(90), 90, "reset forgets the history");

        var stuck = new StuckDetector();
        Check(stuck.Update(new(0, 0), true, 0, 100) == StuckSeverity.None && stuck.Update(new(0, 0), true, 3.1, 100) == StuckSeverity.None,
            "a move needs the whole window to count as stuck");
        Check(stuck.Update(new(0.5, 0), true, 3.2, 100) == StuckSeverity.Mild && stuck.ConsecutiveRecoveries == 1,
            "no progress for the window raises mild");
        Check(stuck.Update(new(0.5, 0), true, 6.0, 100) == StuckSeverity.None, "the window starts over after a blockage");
        Check(stuck.Update(new(0.5, 0), true, 6.4, 100) == StuckSeverity.Moderate && stuck.ConsecutiveRecoveries == 2, "second blockage");
        stuck.RecoveryCompleted();
        Check(stuck.Update(new(0.5, 0), true, 7, 100) == StuckSeverity.None && stuck.ConsecutiveRecoveries == 2, "a recovery re-anchors only");
        Check(stuck.Update(new(9, 0), true, 7.1, 91.9) == StuckSeverity.None && stuck.ConsecutiveRecoveries == 0,
            "closing on the target clears the streak");
        Check(stuck.Update(new(9, 0), false, 7.1, 50) == StuckSeverity.None, "a turn in place anchors first");
        Check(stuck.Update(new(9, 0), false, 10.2, 50) == StuckSeverity.Mild, "turning without moving uses the shorter window");

        // A caller may use other numbers and judge turns itself, as a steering that only reports while moving does.
        var patrolStuck = new StuckDetector(2.4, 0, 1.4);
        Check(patrolStuck.Update(new(0, 0), true, 0, 100) == StuckSeverity.None &&
            patrolStuck.Update(new(1, 0), true, 2.3, 99) == StuckSeverity.None, "a shorter window waits like the default one");
        Check(patrolStuck.Update(new(1, 0), true, 2.4, 99) == StuckSeverity.Mild, "the window is a parameter");
        patrolStuck.RecoveryCompleted();
        Check(patrolStuck.Update(new(1, 0), true, 2.5, 99) == StuckSeverity.None && patrolStuck.ConsecutiveRecoveries == 1,
            "a finished rung re-anchors and keeps the streak");
        Check(patrolStuck.Update(new(1, 0), false, 30, 99) == StuckSeverity.None && patrolStuck.ConsecutiveRecoveries == 1,
            "a zero turn window never counts a turn in place");
        Check(patrolStuck.Update(new(2.5, 0), true, 30.1, 97.5) == StuckSeverity.None && patrolStuck.ConsecutiveRecoveries == 1,
            "moving again after a turn re-anchors first");
        Check(patrolStuck.Update(new(4, 0), true, 30.5, 96) == StuckSeverity.None && patrolStuck.ConsecutiveRecoveries == 0,
            "measured progress towards the target clears the streak");
        patrolStuck.Reset();
        Check(patrolStuck.ConsecutiveRecoveries == 0 && patrolStuck.Update(new(4, 0), true, 40, 96) == StuckSeverity.None,
            "a new target clears the streak and re-anchors");
        Check(patrolStuck.Update(new(4, 0), true, 42.3, 96) == StuckSeverity.None &&
            patrolStuck.Update(new(4, 0), true, 42.5, 96) == StuckSeverity.Mild && patrolStuck.ConsecutiveRecoveries == 1,
            "standing still is stuck once the whole window has passed");

        // A caller that moves in short pulses reports each pause; the window only counts the time it commanded a move.
        var pulses = new StuckDetector(2.4, 0, 1.4);
        pulses.Update(new(0, 0), true, 10, 50);
        pulses.Pause(11);
        Check(pulses.Update(new(0, 0), true, 13.3, 50) == StuckSeverity.None,
            "a reported pause is left out: 3.3 s have passed, but only 1 s of move");
        Check(pulses.Update(new(0, 0), true, 15, 50) == StuckSeverity.Mild, "2.7 s of move is stuck");
        pulses.Reset();
        pulses.Update(new(0, 0), true, 0, 50);
        pulses.Pause(0.5);
        pulses.Pause(0.7);
        pulses.Update(new(0, 0), true, 1, 50);
        Check(pulses.Update(new(0, 0), true, 2.8, 50) == StuckSeverity.None && pulses.Update(new(0, 0), true, 3, 50) == StuckSeverity.Mild,
            "a pause is counted once, from its first report until the next move");
        Check(new StuckDetector().Update(new(0, 0), true, 0, 50) == StuckSeverity.None, "an untouched detector anchors on its first update");
        var approach = new StuckDetector();
        for (int i = 0; i < 3; i++)
        {
            Check(approach.Update(new(0, 0), true, 5 * i, 6) == StuckSeverity.None,
                "a long brake does not count toward approach stall time");
            approach.Pause(5 * i + 1);
        }
        Check(approach.Update(new(0, 0), true, 15, 6) == StuckSeverity.None &&
            approach.Update(new(0, 0), true, 15.25, 6) == StuckSeverity.Mild,
            "short approach pulses accumulate even when no single pulse reaches the continuous watchdog");


        Check(RecoveryLadder.Flight(1, false) is { StopFirst: false, LeadSeconds: 0.05, TailSeconds: 0.06 } &&
            RecoveryLadder.Flight(1, false).Moves.SequenceEqual([new RecoveryMove(RecoveryMoveKind.Back, 0.45),
                new RecoveryMove(RecoveryMoveKind.Climb, 1.3, Dash: true)]), "first flight rung backs off and climbs with a dash");
        Check(RecoveryLadder.Flight(2, false).Moves[1] == new RecoveryMove(RecoveryMoveKind.Climb, 2.0, Dash: true), "second flight rung climbs longer");
        Check(RecoveryLadder.Flight(3, true).Moves.SequenceEqual([new RecoveryMove(RecoveryMoveKind.Back, 0.55),
            new RecoveryMove(RecoveryMoveKind.Strafe, 0.65, Left: true), new RecoveryMove(RecoveryMoveKind.Climb, 1.2)]),
            "third flight rung sidesteps first");
        Check(RecoveryLadder.Ground(StuckSeverity.Mild) is { StopFirst: false } &&
            RecoveryLadder.Ground(StuckSeverity.Mild).Moves[0].Kind == RecoveryMoveKind.ForwardJump, "mild ground blockage keeps moving");
        Check(RecoveryLadder.Ground(StuckSeverity.Severe) is { StopFirst: true } &&
            RecoveryLadder.Ground(StuckSeverity.Severe).Moves[1] == new RecoveryMove(RecoveryMoveKind.ForwardStrafe, 0.36),
            "hard ground blockage stops, backs off and jumps to the right");
        Check(RecoveryLadder.TurnStall().Moves[0] == new RecoveryMove(RecoveryMoveKind.Forward, 0.55), "turn stall pushes forward briefly");
        Check(RecoveryLadder.SkipsWaypoint(true, StuckSeverity.Mild, 4) && !RecoveryLadder.SkipsWaypoint(true, StuckSeverity.Severe, 3) &&
            RecoveryLadder.SkipsWaypoint(false, StuckSeverity.Severe, 0) && !RecoveryLadder.SkipsWaypoint(false, StuckSeverity.Moderate, 5),
            "four blocked flights or one severe ground blockage skip the point");

        var points = new Route("line", "line", "map", "1", 1,
            [new(0, 0, WaypointKind.Pass), new(30, 0, WaypointKind.Pass), new(60, 0), new(90, 0, WaypointKind.Pass), new(95, 0)],
            Flight: true, Purpose: RoutePurpose.FarmShiny, SpatialVersion: 1);
        Check(points.Points.Select(points.CombatStop).SequenceEqual([false, false, true, false, true]),
            "only native S combat stops authorize landing, never a pass beside a combat stop");
        Check(FarmPath.ChainEnd(points, 0) == 2 && FarmPath.ChainEnd(points, 2) == 2 && FarmPath.ChainEnd(points, 3) == 4, "flight chain ends at a combat point");
        Close(FarmPath.EffectiveTimeout(25, 100), 16 + 100 / 6.5, "timeout grows with distance");
        Close(FarmPath.EffectiveTimeout(40, 0), 40, "a longer point limit is kept");
        Close(FarmPath.EffectiveTimeout(25, 1000), 65, "timeout is capped");
        var led = FarmPath.Lead(new(100, 100), 10, 0, 150, 30);
        Close(led.X, 101.5, "a position is led forward by the measured velocity");
        led = FarmPath.Lead(new(100, 100), 10, 0, 900, 30);
        Close(led.X, 106, "a lead never looks further than 600 ms ahead");
        led = FarmPath.Lead(new(100, 100), 90, 0, 300, 30);
        Close(led.X, 109, "a lead is capped at the craft's speeds");
        led = FarmPath.Lead(new(100, 100), 0, 0, 300, 30);
        Close(led.X, 100, "a standstill is not led");
        Close(led.Y, 100, "a standstill holds the point");
        led = FarmPath.Lead(new(100, 100), double.NaN, 5, 300, 30);
        Close(led.X, 100, "a broken velocity is not led");
        led = FarmPath.Lead(new(100, 100), 10, 0, -5, 30);
        Close(led.X, 100, "no lead for a stale clock");
        Check(FarmPath.FlightScanSlot(false, 50, 100) is null && FarmPath.FlightScanSlot(true, 50, 100) == 1 &&
            FarmPath.FlightScanSlot(false, 150, 100) == 2 && FarmPath.FlightScanSlot(true, 150, 100) == 1, "party slot alternates far from the target");

        bool glitch = true;
        Check(FarmPath.FuseYaw(30, 10, null, new(0, 0), true, true, 0, 0, out glitch) == 30 && !glitch, "camera is used when nothing moved");
        Check(FarmPath.FuseYaw(30, 10, new(0, 0), new(0, -5), true, false, 0, 0, out glitch) == 30 && !glitch, "motion only steers in the air");
        Check(FarmPath.FuseYaw(10, null, new(0, 0), new(0, -5), true, true, 0, 0, out _) is { } blended && blended > 2.9 && blended < 3.1,
            "motion outweighs the camera in the air");
        Check(FarmPath.FuseYaw(80, 10, new(0, 0), new(0, -5), true, true, 0, 0, out glitch) == 0 && glitch, "a camera far from the motion is a glitch");
        Check(FarmPath.FuseYaw(80, 10, null, new(0, 0), false, false, 0, 0, out glitch) == 10 && glitch, "a camera jump without a turn is ignored");
        Check(FarmPath.FuseYaw(80, 10, null, new(0, 0), false, false, 200, 0, out glitch) == 80 && !glitch, "a camera jump after a turn is real");
        Check(FarmPath.FuseYaw(null, 10, null, new(0, 0), false, false, 0, 0, out _) == 10, "the last trusted bearing fills a missing camera");

        var confirm = new ConfirmTracker(4, 3);
        Check(new[] { true, false, true, true, true, false }.Select(confirm.ConfirmCurrent)
            .SequenceEqual([false, false, false, true, true, false]), "a confirmed window still requires a current hit");
        confirm.Reset();
        Check(!confirm.Push(true) && !confirm.Push(true) && confirm.Push(true) && confirm.Push(false) && !confirm.Push(false),
            "three of four frames confirm");
        confirm.Reset();
        Check(!confirm.Push(true) && !confirm.Push(true), "reset empties the window");
    }

    private static void CheckSpecialConfirmation()
    {
        var check = new SpecialConfirmation();
        SpecialProof See(long at, bool dual = true, bool aligned = false, double x = 12) =>
            check.Observe(at, x, 22, dual, aligned);
        Check(See(100) == SpecialProof.None && See(100) == SpecialProof.None && See(249) == SpecialProof.None &&
            See(250) == SpecialProof.World, "two separate dual observations at least 150 ms apart");
        check.Reset();
        Check(See(100) == SpecialProof.None && See(250, false) == SpecialProof.None &&
            See(400) == SpecialProof.World, "allow a brief obstruction before the next paired sighting");
        check.Reset();
        Check(See(0) == SpecialProof.None && See(200, x: 34) == SpecialProof.None &&
            See(1400, x: 34) == SpecialProof.None, "do not pool different pins or old sightings");
        check.Reset();
        Check(Enumerable.Range(0, 9).All(i => See(i * 200, false) == SpecialProof.None),
            "repeated single-detector hits cannot hold a line");
        check.Reset();
        Check(See(100, false, true) == SpecialProof.None && See(280, false, true) == SpecialProof.None &&
            See(460, false, true) == SpecialProof.None && See(640, false) == SpecialProof.None &&
            See(820, false, true) == SpecialProof.Templates, "both minimap detectors agree on four of five samples");
        check.Reset();
        var strict = new FarmPreset(true, null, 140, 0, 1, RequireWorld: true);
        Check(Enumerable.Range(0, 7).All(i => check.Observe(200 * i, 12, 22, false, true, strict) == SpecialProof.None) &&
            check.Observe(1500, 12, 22, true, false, strict) == SpecialProof.None &&
            check.Observe(1650, 12, 22, true, false, strict) == SpecialProof.World,
            "world-only corroboration never accepts a minimap-only streak");
        check.Reset();
        var scored = strict with { RequireWorld = false, MinimapScore = .73 };
        Check(Enumerable.Range(0, 6).All(i =>
            check.Observe(200 * i, 12, 22, true, true, scored, .729) == SpecialProof.None) &&
            check.Observe(1200, 12, 22, true, false, scored, .73) == SpecialProof.None &&
            check.Observe(1400, 12, 22, true, false, scored, .74) == SpecialProof.World,
            "weak pins cannot vote through either channel and the score floor is inclusive");
        check.Reset();
        Check(Enumerable.Range(0, 3).All(i =>
            check.Observe(200 * i, 12, 22, false, true, scored, .75) == SpecialProof.None) &&
            check.Observe(600, 12, 22, false, true, scored, .7) == SpecialProof.None &&
            check.Observe(800, 12, 22, false, true, scored, .73) == SpecialProof.Templates,
            "an optional score floor preserves the four-of-five template rule");
    }

    private static void CheckWalkingLock()
    {
        var walk = new WalkingLock();
        WalkDecision See(long time, bool star = true) => walk.Observe(time, time, star, 90000);
        Check(See(0, false) == WalkDecision.Walk && See(100) == WalkDecision.Hold &&
            See(100) == WalkDecision.Hold && See(200) == WalkDecision.Unlock,
            "stop at the first marker and toggle only on fresh confirmation");
        walk.Pressed(200);
        Check(See(549, false) == WalkDecision.Hold && See(550, false) == WalkDecision.Hold &&
            See(650, false) == WalkDecision.Clear && !walk.Pending && walk.Attempts == 0,
            "two fresh negatives after settling clear this lock and restore attempts");
        Check(See(3700) == WalkDecision.Hold && See(3800) == WalkDecision.Unlock,
            "a new lock on the same return can be released independently");
        walk.Pressed(3800);
        Check(See(4150) == WalkDecision.Hold && See(4250) == WalkDecision.Unlock, "first retry");
        walk.Pressed(4250);
        Check(See(4600) == WalkDecision.Hold && See(4700) == WalkDecision.Backoff &&
            See(4800) == WalkDecision.Hold && See(5700, false) == WalkDecision.Hold &&
            See(5800) == WalkDecision.Hold && See(5900) == WalkDecision.Unlock,
            "a persistent star or a single dropout must not resume W during backoff");
        walk.Pressed(5900);
        Check(See(94000) == WalkDecision.Timeout, "a persistent lock obeys the fight timeout");
        walk.Reset();
        Check(!walk.Pending && See(95000, false) == WalkDecision.Walk, "leave no pending toggle after reset");
        walk.Begin(96000);
        Check(See(95999, false) == WalkDecision.Hold && See(96000, false) == WalkDecision.Hold &&
            See(96100, false) == WalkDecision.Clear && walk.Attempts == 0,
            "S exits without toggling when two fresh frames show no lock");
        walk.Begin(97000);
        Check(See(97000) == WalkDecision.Hold && See(97100) == WalkDecision.Unlock, "S exit detects residual lock");
        walk.Pressed(97100);
        Check(See(97450, false) == WalkDecision.Hold && See(97550) == WalkDecision.Hold &&
            See(97650, false) == WalkDecision.Hold && See(97750, false) == WalkDecision.Clear,
            "S exit waits through a one-frame marker dropout before navigation");
    }

    private static void CheckWalkingDirection()
    {
        var drift = new ForwardDrift();
        const StuckSeverity ok = StuckSeverity.None;
        // Real displacements translated to the origin of the return leg.
        drift.Aim(new(0, 0));
        Check(drift.Measure(new(-1.061, 16.726), new(-4.155, 19.415)) == ok &&
            drift.Measure(new(-4.155, 19.415), new(-7.170, 22.066)) == StuckSeverity.Mild,
            "two backwards displacements interrupt a return even at full walking speed");
        drift.Reset(newLeg: false);
        drift.Aim(new(0, 0));
        Check(drift.Measure(new(-7.170, 22.066), new(-10.599, 25.055)) == ok &&
            drift.Measure(new(-10.599, 25.055), new(-13.636, 27.769)) == StuckSeverity.Moderate,
            "continued drift after local steering reset goes to existing relocation");
        Check(drift.Measure(new(0, 12), new(0, 10)) == ok &&
            drift.Measure(new(0, 10), new(0, 12)) == ok &&
            drift.Measure(new(0, 12), new(0, 14)) == StuckSeverity.Mild,
            "clear forward progress restores the local correction opportunity");
        drift.Reset(newLeg: true);
        Check(drift.Measure(new(0, 14), new(0, 16)) == ok, "a new leg forgets the preceding aim");
        drift.Aim(new(8, 0));
        Check(drift.Measure(new(0, 0), new(0, 2)) == ok &&
            drift.Measure(new(0, 2), new(3, 2)) == ok, "an isolated sideways sample is not an orbit");
        drift.Aim(new(3, 9));
        Check(drift.Measure(new(3, 2), new(3, 5)) == ok, "a local detour may lead away from the destination");
        drift.Aim(new(12, 5));
        Check(drift.Measure(new(3, 5), new(6, 5)) == ok &&
            drift.Measure(new(6, 5), new(6, 7)) == ok &&
            drift.Measure(new(6, 7), new(6, 17)) == ok &&
            drift.Measure(new(6, 17), new(6, 19)) == ok, "a turn or a jump in position breaks a drift streak");
        drift.Aim(new(1, 0));
        Check(drift.Measure(new(0, 0), new(-2, 0)) == ok, "an aim inside the sample radius is inconclusive");
        drift.Aim(new(10, 0));
        Check(drift.Measure(new(0, 0), new(-1.39, 0)) == ok &&
            drift.Measure(new(0, 0), new(-1.4, 0)) == ok &&
            drift.Measure(new(-1.4, 0), new(-10.4, 0)) == StuckSeverity.Mild,
            "a new leg starts with a local correction, including both distance limits");
    }
}
