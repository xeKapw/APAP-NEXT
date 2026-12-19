using Apap.Plugins.Home;
using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static int _passed;
    private static void Check(bool correct, string test)
    {
        if (!correct) throw new InvalidOperationException(test);
        _passed++;
    }

    private static void Close(double actual, double expected, string test) =>
        Check(Math.Abs(actual - expected) < 1e-7, test);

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
        var trail = new PatrolTrail();
        var first = trail.Read(1, 1, 2, [new(1, 1), new(2, 2)]);
        Check(first == trail.Read(1, 1, 2, []), "unchanged trail reuses snapshot");
        Check(first == trail.Read(1, 1, 3, [new(2, 2, true)]), "stationary pulse keeps the same rendered path");
        Check(trail.Read(1, 1, 4, [new(2, 2), new(2, 2, true), new(3, 3)]).Length == 3 && first.Length == 2,
            "rolling samples append without duplicating pulse or mutating published trail");
        Check(trail.Read(1, 1, 9, [new(4, 4)]).Length == 1, "missing history breaks trail");
        Check(trail.Read(1, 2, 1, [new(5, 5)]).Single().X == 5, "next patrol round clears trail");
        Check(trail.Read(2, 2, 1, [new(6, 6)]).Single().X == 6, "next run clears trail");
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
        Check(found.OverlayPins(new(), true, true, day).Single().Id == 6, "overlay switches atlas");
        Check(found.OverlayPins(atlas, true, true, day.AddDays(1)).Length == 0, "both scan layers expire");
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
    }

    public static void Main()
    {
        OverlayPins();
        CpuScheduling();
        InteractionMatching();
        ConvertRoutes();
        BossCamping();
        var partyEvidence = new PartyEvidence();
        Check(!PartyEvidence.Recovered(0,.20,.19), "revival needs health above threshold");
        Check(PartyEvidence.Recovered(0,0,.201), "revival accepts third slot");
        Check(partyEvidence.SuspectWipe(0,.02,0), "unknown roster empty");
        Check(!partyEvidence.SuspectWipe(0,.08,0), "uncertain slot");
        Check(!partyEvidence.SuspectWipe(.6,0,0), "solo roster");
        Check(partyEvidence.SuspectWipe(.03,.08,0), "unconfirmed slot cannot establish survival");
        Check(!partyEvidence.SuspectWipe(.6,0,.9), "nonadjacent duo");
        Check(!partyEvidence.SuspectWipe(0,0,.031), "last surviving member");
        Check(partyEvidence.SuspectWipe(0,0,.03), "duo wipe boundary");
        Check(!partyEvidence.SuspectWipe(.5,.6,.7) && !partyEvidence.SuspectWipe(0,.04,0), "trio partial loss");
        var reviewClock = new BossReviewClock();
        reviewClock.Advance(500, true, false);
        reviewClock.Advance(800, true, false);
        reviewClock.Advance(900, false, false);
        reviewClock.Advance(900, true, false);
        Check(reviewClock.ClearMs == 800, "hidden HUD and recovery edges excluded");
        reviewClock.Advance(799, true, false);
        Check(!BossOutcome.MayReview(1,.02,true,true,false,reviewClock.ClearMs), "short visible time after animation");
        reviewClock.Advance(1, true, false);
        Check(reviewClock.ClearMs == 1600, "visible time resumes");
        reviewClock.Advance(100, true, true);
        Check(reviewClock.ClearMs == 0, "renewed combat resets review");
        reviewClock.Advance(300, true, false);
        reviewClock.Advance(1300, true, false);
        reviewClock.Advance(300, true, false, locked: true);
        Check(reviewClock.ClearMs == 0, "lock breaks clear interval");
        reviewClock.Advance(200, true, false, combo: true);
        reviewClock.Advance(200, true, false);
        reviewClock.Advance(201, true, false);
        reviewClock.Advance(1399, true, false);
        Check(reviewClock.ClearMs == 0, "combo hold prevents counting flicker");
        reviewClock.Advance(200, true, false);
        Check(reviewClock.ClearMs == 200, "clear interval resumes after combo");
        Check(!BossOutcome.MayReview(2,.7,true,true,false,3000), "high health loss requires checking lock");
        Check(!BossOutcome.MayReview(2,.7,true,true,false,2999,true), "relock cannot bypass three seconds");
        Check(BossOutcome.MayReview(2,.7,true,true,false,3000,true), "rechecked high health loss permits review");
        Check(!BossOutcome.MayReview(2,null,true,true,false,3500,true), "relock never invents missing health");
        Check(!BossOutcome.MayReview(2,.7,true,true,false,6800,true), "late recheck cannot qualify");
        Check(!BossOutcome.MayReview(2,.7,true,true,true,3600,true), "combat cancels rechecked candidate");
        Check(Geometry.TurnPixels(Geometry.Turn(10,350),3.2) == -64, "turn toward boss across north");
        CheckTurnLearning();
        Check(Geometry.TurnPixels(170,5) == 460, "limit turn before next observation");
        Check(BossOutcome.MayReview(1,.02,true,true,false,1600), "terminal HP permits review");
        Check(BossOutcome.MayReview(1,.25,true,true,false,1600), "last bar quarter boundary");
        Check(!BossOutcome.MayReview(1,.251,true,true,false,1600), "higher health needs separate verification");
        Check(!BossOutcome.MayReview(1,.02,true,true,false,5401), "lost observation timeout");
        Check(!BossOutcome.MayReview(2,.01,true,true,false,2000), "multi-bar transition excluded");
        Check(!BossOutcome.MayReview(0,null,true,true,false,2000), "unknown health excluded");
        Check(!BossOutcome.MayReview(1,.02,true,false,false,2000), "interrupted evidence excluded");
        Check(!BossOutcome.MayReview(1,.02,true,true,true,2000), "ongoing fight excluded");
        Check(!BossOutcome.MayReview(0,.01,true,true,false,100), "brief loss excluded");
        Check(!BossOutcome.MayReview(0,.01,false,true,false,1600), "no engagement excluded");
        Check(!BossOutcome.MayReview(1,.5,true,true,false,1800), "ordinary disengagement excluded");
        var station = new FarmStation(30, 12, 24);
        WorldPoint centerSite = new(100, 100);
        WorldPoint farSite = new(180, 100);
        WorldPoint nearSite = new(135, 100);
        Check(station.ResolveBoss(centerSite, [farSite, nearSite]) == nearSite, "auto includes boundary");
        Check(station.ResolveBoss(centerSite, [farSite]) == null, "auto ignores remote boss");
        Check((station with { Mode = "normal" }).ResolveBoss(centerSite, [centerSite]) == null, "ordinary bypasses boss");
        var wideAuto = station with { Soft = 65, Hard = 0 };
        Check(wideAuto.ResolveBoss(centerSite, [farSite]) == farSite, "auto expands with radius");
        Check(wideAuto.ResolveBoss(centerSite, [new(181,100)]) == null, "auto ignores beyond radius plus 15");
        var forcedSite = station with { Mode = "boss" };
        Check(forcedSite.ResolveBoss(centerSite, []) == null, "empty catalog cannot bind");
        Check(forcedSite.ResolveBoss(centerSite, [farSite]) == farSite, "forced includes 80m boundary");
        Check(forcedSite.ResolveBoss(centerSite, [new(181,100)]) == null, "forced rejects remote site");
        Check(forcedSite.ResolveBoss(centerSite, [farSite,nearSite]) == nearSite, "closest wins");
        Check((forcedSite with { Soft = 70, Hard = 0 }).ResolveBoss(centerSite, [new(205,100)]) != null, "large radius");
        TextAndPacks();
        var remaining = new FlowRule("a", "remainingTime", "gt", "3600");
        var fields = new Dictionary<string, OutputField[]> { ["a"] = [OutputField.Remaining, OutputField.Visit] };
        remaining.Validate(fields);
        Check(remaining.Matches(3601, default) && !remaining.Matches(3600, default), "duration threshold");
        var otherwise = remaining with { Otherwise = true };
        Check(otherwise.Matches(0, default) && !otherwise.Matches(null, default), "missing is not zero");
        Check((otherwise with { Op = "exists" }).Matches(null, default), "missing branch");
        var deadline = new FlowRule("a", "nextVisitTime", "after", "");
        deadline.Validate(fields);
        Check(deadline.Matches(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch), "deadline inclusive");
        try { (deadline with { Op = "bind" }).Validate(fields, "seconds"); Check(false, "instant mismatch"); }
        catch (DataError error) { Check(error.Key == "wf.invalidVariable", "instant cannot bind seconds"); }
        Check(!OutputField.Remaining.Accepts("123") && OutputField.Remaining.Accepts(0), "no implicit conversion");
        var env = new Dictionary<string, Dictionary<string, object>>
        {
            ["a"] = new() { ["remainingTime"] = 4000, ["count"] = 3, ["completed"] = true }
        };
        var no = new FlowRule("a", "count", "lt", "1");
        var unknownRule = new FlowRule("a", "nextVisitTime", "after", "");
        Check(FlowBranch.Evaluate([remaining, no], env, default) == false, "and false");
        Check(FlowBranch.Evaluate([remaining, no with { Or = true }, no], env, default) == true, "AND before OR");
        Check(FlowBranch.Evaluate([no, unknownRule with { Or = true }], env, default) == null, "unknown skips both branches");
        Check(FlowBranch.Evaluate([unknownRule, no], env, default) == false, "unknown and false");
        var decisions = new Dictionary<string, bool?>();
        var branch = new FlowBranch("outer", false, [remaining]);
        var alternateBranch = branch with { Else = true };
        Check(branch.Selected(decisions, env, default), "select If");
        env["a"]["remainingTime"] = 10;
        Check(!alternateBranch.Selected(decisions, env, default), "Else reuses If decision");
        decisions.Clear();
        Check(alternateBranch.Selected(decisions, env, default), "fresh decision next round");
        var inner = new FlowBranch("inner", false, [unknownRule]);
        Check(!inner.Selected(decisions, env, default) && !(inner with { Else = true }).Selected(decisions, env, default),
            "unknown excludes both inner paths");
        var multi = new FlowStep("b", 1, 1, 0, false, 0, false, Bindings: new()
        {
            ["rounds"] = new("a", "count", "bind", ""),
            ["quantity"] = new("a", "count", "bind", ""),
            ["high"] = new("a", "completed", "bind", "")
        });
        var originalMill = new Job("mill");
        Job[] originalJobs = [originalMill];
        var bound = multi.Resolve(originalJobs, 0, env).Jobs[0];
        Check(bound is { Rounds: 3, Quantity: 3, PreferHighQuality: true } && originalJobs[0] == originalMill,
            "bindings compose without mutating the plan");
        var sequence = new Workflow("plan", "test", "08:15", [
            new(2, 10, [new("a", 2, 2, 3, true, 0, false), new("b", 0, 1, 2, false, 10, false)]),
            new(1, 0, [new("c", 1, 1, 0, false, 0, false)])], 30);
        Check(sequence.Validate(3) == 8, "count repeated steps plus shutdown");
        Check(sequence.Passes().Select(p => p.Index).SequenceEqual([0, 0, 2, 0, 0, 2, 2]), "reuse prepared route ranges");
        Check(sequence.Passes().Select(p => p.Gap).SequenceEqual([3, 3, 12, 3, 3, 2, 0]), "gap between passes");
        Check(sequence.NextStart(new(2026, 12, 31, 10, 0, 0)) == new DateTime(2027, 1, 1, 8, 15, 0), "schedule tomorrow");
        Check(sequence.NextStart(new(2026, 12, 31, 8, 0, 0)) == new DateTime(2026, 12, 31, 8, 15, 0), "schedule today");
        try { sequence.Validate(2); Check(false, "reject short queue"); }
        catch (DataError error) { Check(error.Key == "error.queue", "reject short queue"); }
        Check(HomeSchedule.WaitForNest("ap.unknown", null, false, false), "wait through nest opening frame");
        Check(HomeSchedule.WaitForNest("ap.buildings", null, true, false), "do not interrupt nest loading");
        Check(!HomeSchedule.WaitForNest("ap.hatch", null, false, false), "resume when nest settles");
        Check(!HomeSchedule.WaitForNest("ap.unknown", "ap.cost", false, false), "preserve card prompt check");
        Check(!HomeSchedule.WaitForNest("ap.unknown", "ap.blocker", false, true), "process confirmed hatch result");
        string[] units = ["m", "s", "h", "hr", "min"];
        Check(HomeSchedule.Duration("001h10m", units) == 4200, "ignore leading clock glyph");
        Check(HomeSchedule.Duration("1hr30min", units) == 5400, "read selected egg duration");
        Check(HomeSchedule.Duration("1hr60min", units) == 0, "reject invalid minute value");
        Check(HomeSchedule.MeasurementOrder(4, [], [1, 2, 3]).SequenceEqual([-1, 1, 2, 3]), "retain queued eggs without active badge");
        Check(HomeSchedule.MeasurementOrder(4, [0], [1, 3]).SequenceEqual([0, 1, -1, 3]), "missing badge keeps its own slot");
        Check(HomeSchedule.MeasurementOrder(3, [2], [4, 5]).SequenceEqual([2, 4, 5]), "read active detail and sorted queue");
        Check(HomeSchedule.MeasurementOrder(2, [0], [1, 2]).SequenceEqual([0, -1]), "skip ambiguous waiting list");
        Check(HomeSchedule.RowStart([(22, 1), (24, 3)]) == 21, "infer covered building number");
        Check(HomeSchedule.AtListTop(HomeSchedule.RowStart([(2, 1), (4, 3)]), 52), "infer hidden first building from adjacent columns");
        Check(HomeSchedule.AtListTop(HomeSchedule.RowStart([(8, 3)]), 360), "infer covered first row from second row");
        Check(!HomeSchedule.AtListTop(5, 52), "row five at top still needs scrolling up");
        Check(!HomeSchedule.AtListTop(1, 20), "partially clipped first row is not the scroll origin");
        Check(!HomeSchedule.AtListTop(25, 360), "lower rows cannot confirm the origin");
        Check(HomeSchedule.RowStart([(22, 1), (28, 3)]) == 0, "reject conflicting row labels");
        var now = DateTimeOffset.UnixEpoch;
        var plan = HomeSchedule.Plan(10, [4200, 5400, 5400], 2, now);
        var client = new PixelRect(1, 31, 1920, 1080);
        Check(HomeHarvest.Basket(client, false) == new Pixel(382, 762) &&
            HomeHarvest.Basket(client, true) == new Pixel(1666, 906), "basket centres exclude the window border");
        Check(HomeHarvest.ReturnStep("ap.menu", null, 1, true) == HomeHarvest.ReturnAction.Escape &&
            HomeHarvest.ReturnStep("ap.world", "ap.blocker", 2, true) == HomeHarvest.ReturnAction.Escape &&
            HomeHarvest.ReturnStep("ap.world", null, 0, true) == HomeHarvest.ReturnAction.Arrived,
            "harvest starts only at unobstructed world, not the menu");
        Check(HomeHarvest.ReturnStep("ap.home", null, 10, true) == HomeHarvest.ReturnAction.Stop &&
            HomeHarvest.ReturnStep("ap.world", null, 10, true) == HomeHarvest.ReturnAction.Arrived, "bounded initial escape sequence");
        Check(HomeHarvest.ReturnStep("ap.menu", "ap.settlement", 1) == HomeHarvest.ReturnAction.Escape &&
            HomeHarvest.ReturnStep("ap.world", null, 2) == HomeHarvest.ReturnAction.Escape, "only stop at unobstructed menu");
        Check(HomeHarvest.ReturnStep("ap.home", null, 6) == HomeHarvest.ReturnAction.Stop &&
            HomeHarvest.ReturnStep("ap.menu", null, 6) == HomeHarvest.ReturnAction.Arrived, "check last escape before timeout");
        Check(plan.Ends == now.AddMinutes(250) && plan.Visit == now.AddMinutes(220), "queue end and advance visit");
        var alarm = new HatchAlarm();
        var hatchRun = alarm.NewRun();
        var firstDone = HomeSchedule.Plan(22, [5160, 5160, 5160, 5160], 15, now, lead: 0);
        var laterDone = HomeSchedule.Plan(10, [5340, 5400, 5400, 5400], 2, now, lead: 0);
        var unreadable = HomeSchedule.Plan(30, [5400, 0], 25, now, lead: 0);
        Check(HomeSchedule.NextCompletion([laterDone, unreadable, firstDone]) == firstDone && firstDone.Visit == now.AddMinutes(344),
            "wake on earliest whole queue completion, not the first egg or an unknown timer");
        Check(HomeSchedule.NextCompletion([unreadable])?.Visit == now.AddMinutes(10) && HomeSchedule.NextCompletion([]) == null,
            "recheck unknown clocks only if no completion is known");
        Check(HomeSchedule.Plan(10, [60], 2, now, lead: 0).Visit == now.AddMinutes(1), "short queue keeps its actual completion");
        Check(alarm.Set(hatchRun, firstDone.Visit) && !alarm.Take(firstDone.Visit.AddSeconds(-1), false), "wait until whole queue completion");
        var patrolRun = alarm.NewRun();
        Check(!alarm.Take(firstDone.Visit, true) && alarm.Due == firstDone.Visit, "running or paused workflow defers hatch visit");
        Check(alarm.Take(firstDone.Visit.AddMinutes(12), false) && !alarm.Take(firstDone.Visit.AddMinutes(12), false), "start overdue visit once when idle");
        var followUp = alarm.NewRun();
        Check(!alarm.Set(patrolRun, now) && alarm.Set(followUp, plan.Visit.AddHours(4)), "only current run may schedule another visit");
        alarm.Cancel();
        Check(!alarm.Set(followUp, now) && !alarm.Take(now.AddDays(1), false), "stop cancels pending and in-flight scheduling");
        Check(HomeSchedule.Matches(plan, 3, 2, 1800, plan.Visit), "match queue after two completions");
        Check(HomeSchedule.Matches(plan, 3, 2, 0, plan.Visit), "allow detail reading when clock is missing");
        Check(!HomeSchedule.Matches(plan, 3, 1, 0, plan.Visit), "reject overdue active slot without clock");
        Check(!HomeSchedule.Matches(plan, 3, 2, 0, now), "reject premature completions without clock");
        Check(!HomeSchedule.Matches(plan, 3, 2, 7200, plan.Visit), "reject displaced queue");
        var other = HomeSchedule.Plan(22, [13500], 3, now);
        Check(HomeSchedule.Due([plan, other], plan.Visit).SequenceEqual([10, 22]), "combine nearby visits");
        Check(HomeSchedule.Plan(30, [90], 0, now).Visit == now.AddMinutes(5), "bound short waits");
        var unknown = HomeSchedule.Plan(30, [2000, 0], 1, now);
        Check(unknown.Ends == null && unknown.Visit == now.AddMinutes(10), "retry incomplete schedule");
        var survey = new HomeBuildings();
        survey.Add("mill.template", 0);
        survey.Add("mill.5", 0);
        survey.Add("hatch.10", 2);
        survey.Add("hatch.10", 3);
        survey.Add("furnace.9", 2);
        survey.Add("foundry.26", 8);
        Check(survey.Numbers("mill").SequenceEqual([5]) && survey.Numbers("hatch").SequenceEqual([10]) &&
            survey.Scroll("hatch", 10) == 2, "one inventory retains first position of each numbered building");
        Check(SmeltPlan.Conflicts(survey.Smelters).Length == 0, "other building types do not affect smelting");
        survey.Add("foundry.9", 3);
        Check(SmeltPlan.Conflicts(survey.Smelters).SequenceEqual([9, 26]), "conflicting types require title checks before assignment");
        Check(SmeltPlan.Conflicts([("furnace", 11), ("furnace", 13), ("furnace", 9)]).SequenceEqual([9, 11, 13]),
            "an extra candidate must not displace the second furnace");
        Check(!survey.ObserveRows("") && !survey.ObserveRows("") && !survey.ObserveRows("") &&
            !survey.ObserveRows("row.25") && !survey.ObserveRows("row.25") && survey.ObserveRows("row.25") && survey.Complete,
            "blank OCR does not signal end of inventory");
        var savedSurvey = survey.Save(new HomeIndex(), DateTimeOffset.UnixEpoch);
        survey.Clear();
        Check(!survey.Complete && !survey.Smelters.Any() && survey.Numbers("mill").Length == 0, "a fresh harvest clears stale positions");
        Check(ReferenceEquals(savedSurvey, survey.Save(savedSurvey, DateTimeOffset.UtcNow)), "interrupted survey preserves complete inventory");
        survey.Restore(savedSurvey, DateTimeOffset.UnixEpoch.AddHours(1));
        Check(survey.Complete && survey.Scroll("hatch", 10) == 2 && survey.Numbers("mill").SequenceEqual([5]), "reuse inventory across tasks");
        survey.Restore(savedSurvey, DateTimeOffset.UnixEpoch.AddHours(6));
        Check(!survey.Complete, "expire old positions");
        var raw = new HomeIndex(BuildingsChecked: now, Buildings: [new("mill", 19, 11), new("hatch", 10, 2),
            new("furnace", 5, 0), new("furnace", 9, 2), new("furnace", 11, 3), new("furnace", 13, 6),
            new("furnace", 17, 11), new("foundry", 26, 21)]);
        survey.Restore(raw, now);
        Check(ReferenceEquals(raw, survey.ConfirmSmelters(raw, [], now)), "no title readings cannot erase candidates");
        var verified = survey.ConfirmSmelters(raw, [("furnace", 9), ("furnace", 13), ("foundry", 26)], now);
        survey.Restore(verified, now);
        Check(survey.Numbers("furnace").SequenceEqual([9, 13]) && survey.Numbers("foundry").SequenceEqual([26]) &&
            survey.Scroll("mill", 19) == 11 && survey.Scroll("hatch", 10) == 2, "title checks prune only false smelting candidates");
        survey.Restore(raw, now);
        var reused = survey.Save(verified, now.AddHours(1));
        Check(survey.Smelters.Count() == 3 && SmeltPlan.Conflicts(survey.Smelters).Length == 0 && reused.SmeltVerified == now,
            "matching harvest skips repeat probes without extending title validity");
        survey.Restore(reused, now.AddHours(6));
        Check(!survey.Complete, "a later harvest cannot prolong expired verification");
        survey.Restore(raw, now);
        survey.Add("furnace.21", 14);
        Check(survey.Save(verified, now.AddHours(1)).SmeltCandidates == null && SmeltPlan.Conflicts(survey.Smelters).Length == 7,
            "changed building candidates trigger fresh identification");
        var orders = Enumerable.Repeat(new ProductionOrder(-1, 0), 12).ToArray();
        orders[8] = new(6, 500);
        Check(SmeltPlan.Valid(orders), "foundry accepts 500");
        orders[4] = orders[8];
        Check(!SmeltPlan.Valid(orders), "second furnace rejects advanced recipes");
        orders[4] = new(0, 501);
        Check(!SmeltPlan.Valid(orders), "reject amounts over 500");
        Check(SmeltPlan.Quantity(0, 500) == 500 && SmeltPlan.Quantity(150, 115) == 115 &&
            SmeltPlan.Quantity(12, 115) == 12, "zero uses current maximum; explicit quantity capped by stock");
        Check(SmeltPlan.Units([("furnace", 17), ("foundry", 6), ("furnace", 9), ("furnace", 9)])
            .SequenceEqual([("foundry", 6, 8), ("furnace", 9, 0), ("furnace", 17, 4)]), "deduplicate and assign furnace plans by number");
        Check(MillView.ShouldWait("ap.unknown", null, false), "retry a missed mill frame after submitting");
        Check(MillView.RecipesBySlot([(0, 0), (1, 5), (2, 1), (3, 2), (4, 3), (5, 4), (6, 6)])
            .SequenceEqual([0, 5, 1, 2, 3, 4, 6]), "corn flour moves to first row when other recipes are depleted");
        Check(MillView.RecipesBySlot([(0, 0), (1, 5), (1, 5)])[5] == -1, "do not use an unread card's original position");
        Check(MillView.RecipesBySlot([(1, 5), (5, 5)]).All(id => id == -1), "reject duplicate names across cards");
        var order = new Apap.Plugins.Home.MillOrder([5, 1, 3, 0]);
        for (int frame = 1; frame <= 5; frame++)
            Check(!order.ConfirmGray(frame, false) && order.Current == 5, "keep the same recipe beyond four slots");
        Check(!order.ConfirmGray(6, true) && !order.ConfirmGray(6, true) && !order.ConfirmGray(7, false)
            && order.Current == 5, "ignore transient gray and duplicate frames");
        long grayFrame = 8;
        foreach (int id in new[] { 5, 1, 3, 0 })
            Check(order.Current == id && !order.ConfirmGray(grayFrame++, true) && order.ConfirmGray(grayFrame++, true),
                "advance only after persistent gray in selection order");
        Check(order.Current == null && !order.ConfirmGray(grayFrame, true), "do not return to depleted recipes");
        Check(MillView.ShouldWait("ap.mill", "ap.blocker", false), "wait through temporary mill obstruction");
        Check(!MillView.ShouldWait("ap.mill", null, false), "resume verification on clear mill frame");
        Check(!MillView.ShouldWait("ap.unknown", "ap.settlement", true), "process expected collection reward");
        Check(!MillView.ShouldWait("ap.unknown", "ap.cost", false), "preserve protected prompt handling");
        Graph();
        MapMath();
        Check(Geometry.InCorridor(3, 12, 2), "small bearing error inside the stop circle");
        Check(!Geometry.InCorridor(7, 12, 2), "same angle misses at longer range");
        Check(!Geometry.InCorridor(3, 180, 2), "braking heading is not forward");
        Check(!Geometry.InCorridor(3, -22, 1), "left edge misses a narrow stop");
        var takeoff = new Waypoint(0, 0, WaypointKind.Takeoff);
        var air = new Waypoint(1, 2, Travel: Travel.Air);
        Check(Route.LevelFlightLeg(null, takeoff, 0), "explicit first takeoff");
        Check(!Route.GroundLeg(null, takeoff, 0), "ground patrol still skips takeoff");
        Check(Route.LevelFlightLeg(takeoff, air, 0), "level flight after takeoff");
        Check(!Route.LevelFlightLeg(null, air, 0), "do not begin with an airborne leg");
        Check(!Route.LevelFlightLeg(takeoff, air with { Height = 20 }, 0), "no height inference");
        Check(!Route.LevelFlightLeg(takeoff, air with { Layer = 2 }, 0), "cannot change floor in level flight");
        Check(!Route.LevelFlightLeg(air, air with { Kind = WaypointKind.Land }, 0), "no landing from time alone");
        TimedFlight(takeoff, air);
        Routing();
        NavMesh();
        DiscoveryGroups();
        FlightSpeeds();
        BossStart();
        KiboAssociations(new());
        PartyRotation();
        Console.WriteLine($"{_passed} checks passed");
    }

    private static void TimedFlight(Waypoint takeoff, Waypoint air)
    {
        var atlas = new AtlasInfo(Id: "felis");
        var points = new[] { takeoff with { AltitudeSeconds = 2.5 }, air with
            { Kind = WaypointKind.Pass, AltitudeMode = AltitudeMode.Smooth, AltitudeSeconds = -1 }, air with { X = 2, Y = 4 } };
        var sample = new Route("a", "flight", atlas.Id, "1", 1, points, Flight: true).Checked(atlas);
        Check(sample.CanContinueMoving(1), "fly through an aligned smooth segment");
        var hover = sample with { Points = [points[0], points[1] with { AltitudeMode = AltitudeMode.Stop }, points[2]] };
        Check(!hover.CanContinueMoving(1), "stop before a stationary change");
        var plan = new GroundPlanner(atlas, sample).Plan(sample);
        Check(plan.Legs.Length == 2 && plan.Legs.All(x => !x.Gap && x.Travel == Travel.Air), "flight preview");
        Close(plan.Distance, Math.Sqrt(20), "flight length");
        foreach (var bad in new Route[] {sample with { Loop = true }, sample with { Flight = false },
            sample with { Points = [air] }, sample with { Points = [takeoff, air with { AltitudeSeconds = 31 }] },
            sample with { Points = [takeoff, air with { Travel = Travel.Ground }] }})
        {
            bool rejected = false;
            try { bad.Checked(atlas); } catch (DataError ex) when (ex.Key == "route.flight") { rejected = true; }
            Check(rejected, "invalid flight rejected");
        }
        var timer = new VerticalMotion();
        timer.Start(-.95);
        Check(!timer.Ascending && timer.Pulse(0) == 300, "bounded descent");
        Check(timer.Pulse(4000) == 300, "camera gap cannot consume remaining duration");
        timer.Interrupt();
        Check(timer.Pulse(9000) == 300, "interrupt does not advance clock");
        Check(timer.Pulse(9300) == 300 && timer.Pulse(9550) == 100, "last pulse clipped to budget");
        Check(timer.Pulse(9650) == 0 && !timer.Pending, "finished descent");
        timer.Start(.75);
        Check(timer.Ascending && timer.Pulse(13000) == 300, "fresh climb");
    }

    private static void Graph()
    {
        var set = new PageSet("p", ["p.a", "p.b", "p.c", "p.d"], [
            new("p.fast","p.a","p.b",1, Binding:"M"),
            new("p.other","p.a","p.b",2, Hit:"icon"),
            new("p.first","p.a","p.c",1, Binding:"Tab"),
            new("p.second","p.c","p.b",3, Hit:"target"),
            new("p.unavailable","p.b","p.missing",2, Binding:"A"),
            new("p.cost","p.b","p.d",1, Hit:"submit", Reversible:false,Permission:"purchase")]);
        var graph = new PageGraph(set, new("p", ["p.b"], []));
        Check(graph.Rejected.Contains("p.unavailable") && graph.Rejected.Contains("p.b"), "invalid local definitions");
        Check(graph.Neighbors("p.a").SequenceEqual(["p.b", "p.c"]), "deduplicate visible neighbor set");
        Check(!graph.Neighbors("p.missing").Any(), "unknown page has no adjacent page");
        Check(graph.Path("p.a", "p.b", _ => true).Single().Id == "p.fast", "shortest parallel edge");
        Dictionary<string, int> failures = new() { ["p.fast"] = 1 };
        Check(graph.Path("p.a", "p.b", _ => true, failures).Single().Id == "p.other", "ineffective edge cost");
        var alternate = graph.Path("p.a", "p.b", e => e.Hit == null, failures);
        Check(alternate.Length == 2 && alternate[1].Id == "p.second", "only first edge needs visible source");
        Check(graph.Path("p.b", "p.d", _ => true).Length == 0, "no implicit consumption");
        Check(graph.Path("p.b", "p.d", _ => true, permission: "purchase").Length == 1, "allowed effect");
        Check(graph.Path("p.a", "p.a", _ => true).Length == 0, "already at destination");
    }

    private static void MapMath()
    {
        // The map transform is a similarity in physical pixels, independent of a visible player marker.
        Check(Geometry.Settled(new(600, 500), new(598, 504), 1080), "small registration jitter");
        Check(!Geometry.Settled(new(600, 500), new(598, 511), 1080), "map still panning vertically");
        Check(!Geometry.Settled(new(600, 500), new(605, 500), 1080), "map still panning horizontally");
        Check(Geometry.Settled(new(600, 500), new(605, 500), 2160), "projection tolerance follows UI scale");
        var view = new PixelRect(70, 90, 1420, 870);
        foreach (var pin in new[] { view.Center, new Pixel(view.X, view.Y), new Pixel(view.Right - 1, view.Bottom - 1) })
        {
            var clicks = Enumerable.Range(0, 3).Select(i => Geometry.MapSelection(pin, view, 1080, i)).ToArray();
            Check(clicks[0] == pin && clicks.Distinct().Count() == 3 &&
                clicks.All(p => p is { } hit && view.Contains(hit)), "reselect near the pin without clicking outside the map");
            Check(Geometry.MapSelection(pin, view, 1080, 3) == null, "selection retries stop");
        }
        Check(Geometry.MapSelection(new(view.Right, view.Y), view, 1080, 0) == null, "pan before selecting outside the map");
        foreach (var dest in new Pixel[] { new(-490, 4817), new(1550, 250), new(1340, -4700), new(7000, 7000) })
        {
            var (start, end) = Geometry.MapPan(view, dest);
            Check(view.Contains(start) && view.Contains(end), "map drag stays inside observed viewport");
            foreach (int attempt in new[] { 1, 2 })
            {
                var (retryStart, retryEnd) = Geometry.MapPan(view, dest, attempt);
                Check(retryStart != start && view.Contains(retryStart) && view.Contains(retryEnd), "retry changes drag strip inside the map");
                Check(retryEnd.X - retryStart.X == end.X - start.X && retryEnd.Y - retryStart.Y == end.Y - start.Y, "retry preserves drag vector");
            }
            var moved = new WorldPoint(dest.X + end.X - start.X, dest.Y + end.Y - start.Y);
            var center = new WorldPoint(view.Center.X, view.Center.Y);
            Check(moved.DistanceTo(center) < center.DistanceTo(new(dest.X, dest.Y)), "drag brings anchor closer");
        }
        var map = new MapFix(.31, -.19, 547.5, 650.8, view, null, 1, 10);
        Check(map.Position == null, "no inferred position without a marker");
        foreach (var pixel in new Pixel[] { new(70,90), new(1215, 734), view.Center })
            Check(map.Project(map.Unproject(pixel)) == pixel, "inverse map similarity");
        var zoomed = new MapFix(.2, 0, 33, 51, view, new(75,105), 1, 12);
        Check(zoomed.Position == new WorldPoint(48,72), "marker locates actual position");
        Check(zoomed.Project(new(83,101)) == new Pixel(250,250), "map zoom and pan");
        WorldPoint a = new(7, 8);
        for (int deg = 0; deg < 360; deg++)
        {
            var b = Geometry.Offset(a, deg, 30);
            Close(Geometry.Turn(deg, Geometry.Bearing(a, b)), 0, "bearing");
            Close(Geometry.Project(Geometry.Lerp(a, b, .7), a, b), .7, "project");
        }
        Close(Geometry.Turn(358, 2), 4, "clockwise wrap");
        Close(Geometry.Turn(2, 358), -4, "counterclockwise wrap");
        Close(Geometry.Project(a, a, a), 0, "zero length");
        Check(Geometry.Intersects(new(0, 0), new(3, 0), new(1, 0), new(2, 0)), "collinear overlap");
        Check(!Geometry.Intersects(new(0, 0), new(3, 0), new(4, 0), new(5, 0)), "collinear separation");
        Check(Geometry.Crossed(new(2, 2), new(6, 2), new(4, 2), .5, 7), "pass through point");
        Check(!Geometry.Crossed(new(2, 2), new(90, 2), new(4, 2), .5, 7), "jump is not passage");
        var cursor = new PathCursor([new(0,0), new(30,30), new(0,30), new(30,0)]);
        cursor.Aim(new(15, 15), 30, 1);
        Check(cursor.Segment == 0, "no branch hopping");
        Check(cursor.Aim(new(29, 29), 8, 2) == new WorldPoint(30,30), "stop lookahead at hard turn");
        cursor.Aim(new(29, 30), 7, 3);
        Check(cursor.Segment == 1, "contiguous advance");
    }

    private static void Routing()
    {
        var atlas = new AtlasInfo(Width: 100, Height: 100, MetersPerPixel: 1);
        WorldPoint[] square = [new(35,30),new(65,30),new(65,70),new(35,70)];
        var route = new Route("test","test", atlas.Id,atlas.Version,1,
            [new(5, 50), new(95, 50)], [square], []);
        var straight = route with { Points = [new(5,5),new(15,5,WaypointKind.Pass),new(30,5)] };
        Check(straight.CanContinueMoving(1), "continuous pass segment");
        Check(!straight.CanContinueMoving(0) && !straight.CanContinueMoving(2), "endpoint brakes");
        var flight = route with { Flight = true, Points = [
            new(5, 50, WaypointKind.Takeoff), new(15, 50, WaypointKind.Pass, Travel: Travel.Air),
            new(30, 50, WaypointKind.Stop, Travel: Travel.Air)] };
        var airPlanner = new GroundPlanner(atlas, flight);
        bool Rejoin(Waypoint middle, Waypoint end) => airPlanner.CanRejoinFlight(
            flight with { Points = [flight.Points[0], middle, end] }, 1, new(10,50));
        var via = flight.Points[1];
        var end = flight.Points[2];
        Check(Rejoin(via, end), "blocked pass can rejoin directly before the next stop");
        Check(!Rejoin(via with { Kind = WaypointKind.Stop }, end), "cannot bypass a stop");
        Check(!Rejoin(via with { AltitudeMode = AltitudeMode.Smooth, AltitudeSeconds = 1 }, end),
            "cannot bypass even a smooth ascent");
        Check(!Rejoin(via, end with { Layer = 1 }), "cannot rejoin across layers");
        Check(!Rejoin(via, end with { X = 15, Y = 60 }), "do not cut a corner");
        Check(!Rejoin(via, end with { X = 90 }), "bypass respects fences");
        Check(!airPlanner.CanRejoinFlight(flight, 1, new(10, 80)), "unrelated parallel track");
        Check(!airPlanner.CanRejoinFlight(flight, 2, new(20, 50)), "cannot bypass last point");
        var bend = straight with { Points = [new(5,5),new(15,5,WaypointKind.Pass),new(15,15)] };
        Check(!bend.CanContinueMoving(1), "reorient before sharp bend");
        var transfer = straight with { Points = [new(5,5),new(15,5,WaypointKind.Pass),new(25,5,Teleport:new(8,8))] };
        Check(!transfer.CanContinueMoving(1), "brake before map transition");
        var mandatory = straight with { Points = [new(5,5),new(15,5,WaypointKind.Interact),new(25,5)] };
        Check(!mandatory.CanContinueMoving(1), "interactions always require confirmation");
        var planner = new GroundPlanner(atlas, route.Checked(atlas));
        Check(!planner.Reaches(new(66,50,Radius:35),new(34,50),null,1), "fence across arrival radius");
        Check(!planner.Reaches(new(66,50,WaypointKind.Pass),new(75,50),new(32,50),50),
            "fence across a measured segment");
        Check(planner.Reaches(new(25,15,WaypointKind.Pass),new(30,15),new(21,15),10),
            "continuous unobstructed crossing");
        var path = planner.Plan(route).Legs.Single().Path;
        Check(path.Length >= 4, "obstacle detour");
        for (int i = 1; i < path.Length; i++) Check(planner.Clear(path[i-1],path[i]), "no wall clipping");
        Check(planner.Find(new(50, 50), new(0, 0)).Length == 0, "blocked start");
        Check(planner.Find(new(50, 90), new(35, 30)).Length == 0, "fence corner");
        Check(planner.Find(new(5, 5), new(15, 5)).Length == 2, "straight");
        Check(planner.Find(new(5,5), new(15,5), obstruction: new(10,5)).Length > 2, "transient obstacle");
        Check(planner.Connect(new(5,5),new(15,5, Layer:1)).Length == 0, "no floor jump");
        Check(planner.Connect(new(5,5),new(15,5, Travel:Travel.Air)).Length == 0, "no guessed altitude");
        Check(!Route.GroundLeg(new(2,3,Layer:1),new(5,3,Layer:1),0), "skipped layer is not a landing");
        Check(!Route.GroundLeg(new(2,3,WaypointKind.Takeoff),new(5,3),0), "no ground continuation after takeoff");
        var layered = route with { Points = [new(5,5),new(30,5,Layer:1),new(40,5,Layer:1)] };
        Check(new GroundPlanner(atlas, layered).Plan(layered).Legs.All(l => l.Gap), "same-layer legs on unreachable floor");
        var split = route with { Fences = [[new(49,0),new(51,0),new(51,99.99),new(49,99.99)]] };
        Check(new GroundPlanner(atlas, split).Plan(split).Legs[0].Gap, "explicit gap");
        var road = route with { Fences = [], Roads = [[new(5,45),new(95,45)]] };
        var pathOnRoad = new GroundPlanner(atlas, road).Plan(road).Legs.Single().Path;
        Check(pathOnRoad.Any(p => p.Y < 47), "prefer road");
        Check(new GroundPlanner(atlas, route).Plan(route with { Loop = true }).Legs.Length == 2, "loop");
        try
        {
            (route with { Points = [new(-1,0)] }).Checked(atlas);
            Check(false, "bounds");
        }
        catch (DataError error) { Check(error.Key == "route.bounds", "bounds reason"); }
        var rows = Enumerable.Range(0, 12).Select(i => new WorldPoint[]
            { new(6 + i * 7, 15), new(9 + i * 7, 15), new(9 + i * 7, 39), new(6 + i * 7, 39) }).ToArray();
        var indexed = new GroundPlanner(atlas, route with { Fences = rows });
        var rng = new Random(33);
        for (int i = 0; i < 240; i++)
        {
            WorldPoint a = new(rng.NextDouble() * 99, rng.NextDouble() * 99);
            WorldPoint b = new(rng.NextDouble() * 99, rng.NextDouble() * 99);
            bool collision = rows.Any(poly => Geometry.Inside(a, poly) ||
                Enumerable.Range(0,poly.Length).Any(k => Geometry.Intersects(a,b,poly[k],poly[(k+1) % poly.Length])));
            Check(indexed.Clear(a,b) == !collision, "spatial index agrees with direct geometry");
        }
        for (int i = 0; i < 120; i++)
        {
            WorldPoint a = new(rng.NextDouble()*30, rng.NextDouble()*99);
            WorldPoint b = new(70+rng.NextDouble()*29, rng.NextDouble()*99);
            var line = planner.Find(a, b);
            Check(line.Length >= 2 && line[0] == a && line[^1] == b, "endpoint conservation");
            for (int j = 1; j < line.Length; j++)
                Check(planner.Clear(line[j-1],line[j]), "random segment preserves exclusion");
        }
    }
}
