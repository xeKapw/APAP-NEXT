namespace Apap.Core;

public sealed partial class Engine
{
    private async Task<bool> ExecuteQueue(Job[] jobs, CancellationToken lifetime, Func<Job, IActivity> create,
        int first = 0, int? count = null, FlowProgress? flow = null, Action<ModuleLog, bool>? report = null)
    {
        int end = first + (count ?? jobs.Length);
        while (true)
        {
            var started = DateTimeOffset.UtcNow;
            var (done, restart) = await ExecuteBatch(GameDay.Of(started), jobs, lifetime, create,
                first, count, flow, report).ConfigureAwait(false);
            if (restart == null) return done;
            // ExecuteBatch has released the input lease and closed the prior journal batch.
            // A rollover is not a route failure. Reload resume marks and reset rounds/retries.
            first = restart.Value;
            if (count.HasValue) count = end - first;
            _log.Add("task.dayRestart", $"start={started:O} route={jobs[first].RouteId}");
        }
    }

    // The interval of a task that loops on its own. Whatever is already past is not waited for.
    private async Task RoundInterval(RunContext run, int seconds, CancellationToken lifetime)
    {
        long deadline = (run.FirstEndedMs ?? run.NowMs) + seconds * 1000L;
        run.Stage("task.interval", seconds.ToString());
        long left;
        while ((left = deadline - Environment.TickCount64) > 0)
        {
            while (Paused(lifetime)) await Task.Delay(70, lifetime).ConfigureAwait(false);
            run.Status("task.interval");
            await Task.Delay((int)Math.Min(left, 200), lifetime).ConfigureAwait(false);
        }
    }
}
