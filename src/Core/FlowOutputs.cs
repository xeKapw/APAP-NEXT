namespace Apap.Core;

public sealed record OutputField(string Key, string Type)
{
    public static readonly OutputField[] Common = [
        new("completed", "bool"), new("status", "text"), new("error", "text"),
        new("duration", "seconds"), new("count", "int"), new("total", "int")];
    public static readonly OutputField Result = new("result", "text");
    public static readonly OutputField Skipped = new("skipped", "int");
    public static readonly OutputField Actions = new("actions", "int");
    public static readonly OutputField Remaining = new("remainingTime", "seconds");
    public static readonly OutputField Completion = new("completionTime", "instant");
    public static readonly OutputField Visit = new("nextVisitTime", "instant");

    public bool Accepts(object value) => Type switch
    {
        "bool" => value is bool, "text" => value is string, "int" => value is int,
        "seconds" => value is int and >= 0, "instant" => value is DateTimeOffset, _ => false
    };
}

public sealed record FlowRule(string Source, string Field, string Op, string Value, bool Otherwise = false, bool Or = false)
{
    public void Validate(Dictionary<string, OutputField[]> prior, string? target = null)
    {
        if (string.IsNullOrWhiteSpace(Source)) throw new DataError("wf.invalidVariable");
        var type = prior.GetValueOrDefault(Source)?.FirstOrDefault(f => f.Key == Field)?.Type;
        bool valid = type != null && Value != null && (target != null
            ? Op == "bind" && !Otherwise && type == target
            : Op == "exists" || (type switch
            {
                "bool" => Op == "eq" && bool.TryParse(Value, out _),
                "text" => Op is "eq" or "contains",
                "instant" => Op is "before" or "after",
                _ => Op is "eq" or "gt" or "lt" && int.TryParse(Value, out _)
            }));
        if (!valid) throw new DataError("wf.invalidVariable");
    }

    public object? Read(Dictionary<string, Dictionary<string, object>> env) =>
        env.GetValueOrDefault(Source)?.GetValueOrDefault(Field);

    public bool Matches(object? actual, DateTimeOffset now)
    {
        if (Op == "exists") return (actual != null) != Otherwise;
        if (actual == null) return false;
        bool match = actual switch
        {
            bool b => b == bool.Parse(Value),
            string s => Op == "eq" ? s == Value : s.Contains(Value, StringComparison.Ordinal),
            DateTimeOffset time => Op == "before" ? now < time : now >= time,
            int n => Op switch { "gt" => n > int.Parse(Value), "lt" => n < int.Parse(Value), _ => n == int.Parse(Value) },
            _ => false
        };
        return match != Otherwise;
    }
}

public sealed record ModuleLog(long AttemptId, Guid? FlowId, string StepId, int Round, int Repeat,
    string Plugin, string Category, string RouteId, int JobRound, int Retry, DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt, long DurationMs, string Status, string Error, Dictionary<string, object> Outputs,
    string Summary, string[] Warnings, PackVersion? SourcePack = null, int? CompletedActions = null)
{
    public static ModuleLog FromRun(HistoryRow run, Job job, RunSlot slot, FlowProgress? flow, bool began,
        DateTimeOffset finishedAt, Dictionary<string, object> submitted, string summary, string[] warnings)
    {
        bool done = run.Status == "task.done";
        bool keepEvidence = done || run.Status == "task.partial";
        // Confirmed actions belong to the attempt even when no business outputs can be published.
        var values = keepEvidence ? new Dictionary<string, object>(submitted) : new Dictionary<string, object>();
        values["completed"] = done;
        values["status"] = run.Status;
        values["duration"] = (int)Math.Ceiling(run.DurationMs / 1000d);
        values["count"] = run.GoalIndex;
        if (began) values["total"] = run.GoalCount;
        if (run.Reason.Length > 0) values["error"] = run.Reason;
        return new(run.Id, flow?.Id, flow?.Step ?? "", flow?.Round ?? 1, flow?.Repeat ?? 1, run.Plugin,
            job.Category, run.RouteId, slot.Round, slot.Retry, run.Time, finishedAt, run.DurationMs, run.Status,
            run.Reason, values, keepEvidence && summary.Length > 0 ? summary : run.Status, warnings,
            job.SourcePack, run.CompletedActions);
    }
}

public sealed record FlowReport(int Succeeded = 0, int Failed = 0, int Retries = 0, int Excluded = 0,
    int Cancelled = 0, ModuleLog[]? Recent = null)
{
    public FlowReport Add(ModuleLog entry, bool retrying) => this with
    {
        Succeeded = Succeeded + (entry.Status == "task.done" ? 1 : 0),
        Cancelled = Cancelled + (entry.Status == "task.stopped" ? 1 : 0),
        Failed = Failed + (!retrying && entry.Status is not ("task.done" or "task.stopped") ? 1 : 0),
        Retries = Retries + (entry.Retry > 0 ? 1 : 0),
        Recent = [entry, .. (Recent ?? []).Take(11)]
    };
}

public sealed record FlowBranch(string Id, bool Else, FlowRule[] Rules)
{
    public bool Selected(Dictionary<string, bool?> decisions, Dictionary<string, Dictionary<string, object>> env, DateTimeOffset now)
    {
        if (!decisions.TryGetValue(Id, out var choice))
            decisions[Id] = choice = Evaluate(Rules, env, now);
        return choice == !Else;
    }

    // AND binds more tightly than OR. Unknown is distinct from false.
    public static bool? Evaluate(FlowRule[] rules, Dictionary<string, Dictionary<string, object>> env, DateTimeOffset now)
    {
        bool? result = false, term = true;
        foreach (var rule in rules)
        {
            if (rule.Or)
            {
                result |= term;
                term = true;
            }
            var value = rule.Read(env);
            term &= value == null && rule.Op != "exists" ? (bool?)null : rule.Matches(value, now);
        }
        return result | term;
    }
}
