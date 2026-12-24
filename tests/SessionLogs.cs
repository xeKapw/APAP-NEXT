using Apap.Core;
using System.Text.Json;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void SessionLogs()
    {
        AttemptLogs();
        using var log = new RecentLog
        {
            Classify = key => key == "task.retry" ? ("warning", "hint.task") : default
        };
        for (int i = 0; i < 12; i++) log.Add("task.progress", i.ToString());
        log.Add("task.retry");
        Check(log.Focus is { Level: "warning", Hint: "hint.task" }, "show a warning when no error has occurred");
        log.Add("route.version", failure: true);
        log.Add("task.failed");
        for (int i = 0; i < 41; i++) log.Add("task.retry", i.ToString());
        for (int i = 0; i < 401; i++) log.Add("task.progress");
        var snapshot = log.MarkSession();
        Check(snapshot.Focus is { Key: "route.version", Level: "error" } && snapshot.Recent.All(line => line.Level == null),
            "an error survives retries and log rotation");
        Check(snapshot.Context.Length == 17 && snapshot.Context[0].Detail == "3" && snapshot.Context[10] == snapshot.Focus &&
            snapshot.Context[^1].Detail == "4", "capture ten events before and six after the issue");
        Check(snapshot.Issues.Length == 40 && snapshot.Issues[0].Detail == "1" && snapshot.Issues[^1].Detail == "40",
            "bound the separate issue history");
        log.Add("task.exception", failure: true);
        Check(log.Focus?.Key == "task.exception" && snapshot.Focus?.Key == "route.version",
            "an export keeps the issue at the time it was requested");
        log.ResetIssues();
        log.Add("task.retry");
        var next = log.MarkSession();
        Check(next.Issues.Length == 1 && next.Context.Length == 1 && next.Focus?.Key == "task.retry",
            "new task does not inherit focus or preceding context from the previous task");
        using var capture = new RecentLog
        {
            Classify = key => key == "device.captureBlack" ? ("warning", "hint.capture") : default,
            SessionFilter = key => key.StartsWith("device.capture", StringComparison.Ordinal)
        };
        capture.Add("device.captureBlack");
        capture.Add("device.captureRecovered");
        for (int i = 0; i < 401; i++) capture.Add("task.progress");
        Check(capture.Live(true) is { Focus: null, Issues.Length: 1, Session.Length: 2, Lines.Length: 80 },
            "capture recovery clears the current alert without dropping the separate session tail");
        capture.Add("route.version", failure: true);
        capture.Add("device.captureRecovered");
        Check(capture.Live(true)?.Focus?.Key == "route.version", "recovery cannot clear an unrelated error");

        var start = new DateTimeOffset(2026, 12, 19, 22, 0, 0, TimeSpan.FromHours(8));
        var boundary = new DateTimeOffset(2026, 12, 21, 20, 0, 0, TimeSpan.Zero);
        var current = LogRetention.NewSession(boundary);
        Check(LogRetention.ValidSession(current) && !LogRetention.ValidSession(current + ".log") &&
            !LogRetention.ValidSession(current[..20] + "../a.log") && !LogRetention.ValidSession("20261219"),
            "only launch identifiers are accepted for backend handover");
        var ids = Enumerable.Range(0, 12).Select(i => LogRetention.NewSession(start.AddMinutes(i))).ToArray();
        var sessions = ids.Concat(ids).Select(id => (id, start.Date));
        var keep = LogRetention.Retained(sessions, boundary.AddSeconds(-1), current);
        Check(keep.Count == 12 && keep.Contains(current) && !keep.Contains(ids[0]) && keep.Contains(ids[1]),
            "last twelve launches including current, independent of number of archives");
        Check(LogRetention.Retained(sessions, boundary, current).SetEquals([current]),
            "expire at 04:00 Beijing on day three");
        var id = ids[0];
        var package = $"F11-{id}-20261220-010002-000-12.zip";
        Check(LogRetention.Identify("run-", $"run-{id}.log.001", boundary) == null &&
            LogRetention.Identify("run-", $"run-{id}.log.incomplete", boundary) == null &&
            LogRetention.Identify("run-", $"run-{id}.log.incomplete", boundary, includeMarker: true)?.Id == id,
            "only cleanup includes the incomplete marker; noncanonical backup suffixes are never volumes");
        Check(LogRetention.Identify("run-", $"run-{id}.log.3", boundary)?.Id == id &&
            LogRetention.Identify("F11-", package, boundary)?.Id == id &&
            LogRetention.Identify("F11-", package + $".{Guid.NewGuid():N}.tmp", boundary)?.Id == id &&
            LogRetention.Identify("events-", $"events-{id}.jsonl.2", boundary)?.Id == id,
            "parts, rotated traces, numbered archives and interrupted writes share the session");
        Check(LogRetention.Identify("F11-", package + ".backup.tmp", boundary) == null &&
            LogRetention.Identify("F11-", "manual.zip", boundary) == null &&
            LogRetention.Identify("run-", $"run-{id}.log.old", boundary) == null,
            "reject unrelated names");
        Check(LogRetention.Identify("run-", "run-20261219.log", start.AddHours(3))?.Day == start.Date.AddDays(1),
            "legacy retention accounts for Beijing date of last write");
    }

    private static void AttemptLogs()
    {
        var start = DateTimeOffset.UnixEpoch;
        var job = new Job("mill") { SourcePack = new("daily", "1.0.0") };
        var slot = new RunSlot(10, 0, 2, 1);
        var row = new HistoryRow(12, start, job.Plugin, "", "task.running", 0, 3, 0);
        var live = new ProgressView(GoalIndex: 1, CompletedActions: 4);
        var submitted = new Dictionary<string, object> { ["actions"] = 4 };
        ModuleLog Entry(HistoryRow result, bool began = true) => ModuleLog.FromRun(result, job, slot, null,
            began, start.AddMilliseconds(result.DurationMs), submitted, "home.scheduled", []);

        var early = Entry((row with { GoalCount = 0 }).Finish("task.stopped", new(), 0, ""), false);
        Check(early.AttemptId == row.Id && early.StartedAt == row.Time && early.SourcePack == job.SourcePack &&
            early.JobRound == slot.Round && early.Retry == slot.Retry && early.CompletedActions == 0 &&
            !early.Outputs.ContainsKey("total") && !early.Outputs.ContainsKey("actions"),
            "cancellation before activity creation keeps attempt identity without inventing a total or evidence");
        foreach (string status in new[] { "task.stopped", "task.failed", "task.unavailable", "task.partial", "task.done" })
        {
            var result = row.Finish(status, live, 1001, "home.timeout");
            var entry = Entry(result);
            bool publish = status is "task.done" or "task.partial";
            string error = status is "task.done" or "task.stopped" ? "" : "home.timeout";
            Check(entry.Status == result.Status && entry.Error == result.Reason && entry.Error == error &&
                entry.Outputs.GetValueOrDefault("error") as string == (error == "" ? null : error) &&
                entry.DurationMs == result.DurationMs && entry.Outputs["duration"] is 2 &&
                entry.CompletedActions == 4 && result.CompletedActions == 4 && entry.Outputs["count"] is 1 &&
                entry.Outputs["total"] is 3, $"{status}: confirmed actions and progress are independent");
            Check((bool)entry.Outputs["completed"] == (status == "task.done") &&
                entry.Outputs.ContainsKey("actions") == publish && entry.Summary == (publish ? "home.scheduled" : status),
                $"{status}: only completed and partial results expose submitted evidence");
        }
        var old = JsonSerializer.Serialize(early with { CompletedActions = null, SourcePack = null }, JsonFile.Options);
        Check(JsonSerializer.Deserialize<ModuleLog>(old, JsonFile.Options) is { CompletedActions: null, SourcePack: null },
            "old module payloads have no action snapshot");
    }
}
