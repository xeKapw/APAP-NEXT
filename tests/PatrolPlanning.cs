using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void PatrolPlanning()
    {
        var plan = new JobPlan("sample", "felis", () => "{}", true, "key");
        Job Line(string id) => new("patrol", id, Rounds: 2, Resume: true) { Plan = plan };
        Job[] jobs = [Line("first"), Line("green"), Line("last")];
        var beforeReset = new DateTimeOffset(2026, 12, 24, 19, 59, 59, TimeSpan.Zero);
        var reset = beforeReset.AddSeconds(1);
        var day = GameDay.Of(beforeReset);
        Check(day == new DateOnly(2026, 12, 24) && GameDay.Start(day.AddDays(1)) == reset &&
            GameDay.Of(beforeReset.ToOffset(TimeSpan.FromHours(14))) == day &&
            GameDay.Of(reset.ToOffset(TimeSpan.FromHours(-10))) == day.AddDays(1) &&
            GameDay.Of(reset.AddHours(-4)) == day, "Beijing reset independent of host time zone and midnight");
        var patrol = jobs.Select(j => j with { Plan = plan with { RestartOnNewDay = true } }).ToArray();
        Check(JobPlan.RestartIndex(patrol, 0, 2, day, beforeReset) == null &&
            JobPlan.RestartIndex(patrol, 0, 2, day, reset) == 0 &&
            JobPlan.RestartIndex(patrol, 1, 2, day, reset) == 1 &&
            JobPlan.RestartIndex(patrol, 0, 1, day.AddDays(1), reset) == null &&
            JobPlan.RestartIndex(jobs, 0, 1, day, reset) == null,
            "roll over a selected patrol once without restarting prior workflow steps");
        var results = new Dictionary<string, bool> { ["first"] = false, ["green"] = true };
        var selection = jobs.Where(job => !job.SkipCompleted(results)).ToArray();
        var slot = new RunSlot(1, 0, 1, 0);
        Check(slot.Upcoming(selection) is [{ RouteId: "last", Rounds: 2 }], "skip a completed line in the middle");
        Check((slot with { Index = 1 }).Upcoming(selection).Length == 0, "filtered slot has no trailing jobs");
        results["first"] = true;
        Check(jobs.Where(job => !job.SkipCompleted(results)).ToArray() is [{ RouteId: "last" }],
            "skip leading green lines but keep an untried route");
        results["last"] = true;
        Check(jobs.All(job => job.SkipCompleted(results)), "an all-green selection has no pending route");
        results["first"] = false;
        Check(slot.Upcoming(jobs.Where(job => !job.SkipCompleted(results)).ToArray()).Length == 0,
            "trailing green lines are not upcoming");
        Check(!(jobs[1] with { Resume = false }).SkipCompleted(results) &&
            !(jobs[1] with { Plan = null }).SkipCompleted(results), "resume is opt-in per job");
        Check(slot.SampleKey(jobs[0], true, false, 3, 3) == "key", "complete timing sample");
        Check(slot.SampleKey(jobs[0], false, false, 3, 3) == null && slot.SampleKey(jobs[0], true, false, 2, 3) == null &&
            slot.SampleKey(jobs[0], true, true, 3, 3) == null &&
            (slot with { Retry = 1 }).SampleKey(jobs[0], true, false, 3, 3) == null, "exclude skips, partial, pause and retry");

        var ground = new Route("line", "route", "felis", "1", 1, [new(0, 0), new(30, 40)]);
        var flight = ground with { Flight = true, SpatialVersion = 1,
            Points = [new(0, 0, Teleport: new(0, 0)), new(67, 0, Travel: Travel.Air, DwellSeconds: 4)] };
        var timed = flight with { FlightReference = FlightSpeed.ReferencePanel };
        string fast = PatrolDuration.Key(timed);
        var history = new long[] { 10000, 20000, 30000, 40000, 50000, 90000 }.ToLookup(_ => fast);
        PatrolDuration Time(Route route, int panel = 900) => PatrolDuration.For(route, history, 5, panel, null);
        Check(Time(timed) == new PatrolDuration(30000, 5), "use only the newest five matching samples");
        Check(Time(timed with { Revision = 2, Id = "copy" }).Samples == 5, "content-equivalent copy");
        Check(Time(flight) == new PatrolDuration(30000, 0), "different mode uses flight, teleport and dwell fallback");
        var start = timed.Points[0] with { Kind = WaypointKind.Takeoff, AltitudeSeconds = 4 };
        var hold = timed with { Points = [start, timed.Points[1]] };
        Check(Time(hold with { Points = [start with { AltitudeSeconds = -65 }, timed.Points[1]] }).DurationMs == 95000,
            "patrol estimate includes the entire long descent");
        var moving = hold with { Points = [start with { AltitudeMode = AltitudeMode.Smooth }, timed.Points[1]] };
        Check(Time(hold).DurationMs == 34000 && Time(moving).DurationMs == 30000 &&
            Time(hold, 800).DurationMs - Time(moving, 800).DurationMs > 4000,
            "900-speed hold adds time at rest and overlaps the outgoing leg in flight");
        Check(Time(timed with { Points = [timed.Points[0], timed.Points[1] with {
            AltitudeSeconds = -4, AltitudeMode = AltitudeMode.Smooth }] }).DurationMs > 30000,
            "the last point brakes before its vertical action");
        Check(Time(flight with { Points = [flight.Points[0], new(134, 0, Travel: Travel.Air)] }).Samples == 0,
            "edited course invalidates history");
        Check(Time(ground).DurationMs == 10000 && Time(ground with { Loop = true }).DurationMs == 20000,
            "walking speed and closing leg");
        var takeoff = flight.Points[0] with { Vertical = new(1, Z: 50) };
        var climb = flight.Points[1] with { Vertical = new(1, Z: 75) };
        var smooth = Time(flight with { Points = [takeoff, climb] });
        var stop = Time(flight with { Points = [takeoff, climb with { StationaryAltitude = true }] });
        Check(stop.DurationMs > smooth.DurationMs && smooth.DurationMs >= 30000, "stationary climb adds to travel time");
    }
}
