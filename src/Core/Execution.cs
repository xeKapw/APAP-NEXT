namespace Apap.Core;

public sealed record ProductionOrder(int Recipe, int Quantity);

public sealed record Job(string Plugin, string RouteId = "", int Rounds = 1, bool Resume = false, string Category = "",
    int Recipe = 0, int Quantity = 1, int[]? Recipes = null, bool PreferHighQuality = false, bool Loop = false, int IntervalSec = 0,
    bool Rescan = false, int FightSeconds = 90, string[]? Axis = null, int Delay = 300,
    int Cooldown = 5, int Dwell = 0,
    bool Smart = false, int Soft = 0, int Hard = 0, bool Collect = true, int DeathRetryCount = 0,
    ProductionOrder[]? Orders = null, bool AutoVisit = false)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public JobPlan? Plan { get; init; }
}
public sealed record PluginSpec(string Id, string NameKey, string Version, string[] Fields, params OutputField[] Extra)
{
    public OutputField[] Outputs => [.. OutputField.Common, .. Extra];
}
public enum RunState { Idle, Running, Paused, Stopped, Done, Failed }
public enum StepResult { Continue, Done, Partial, Unavailable, Review }

/// <summary>A new instance owns one round and one goal. All volatile navigation state is reset on resume.</summary>
public interface IActivity : IDisposable
{
    string Label { get; }
    string MapId => "";
    int RetryLimit => 0;
    int Count { get; }
    void Reset();
    ValueTask<StepResult> AdvanceAsync(Frame? frame, RunContext run, CancellationToken cancel);
}

public sealed record ProgressView(
    string Status = "task.idle", string Page = "", string Overlay = "",
    int GoalIndex = 0, WorldPoint? Target = null, WorldPoint? Pose = null,
    double? HeadingDeg = null, double? CameraDeg = null, double Confidence = 0,
    WorldPoint[]? Prediction = null, WorldPoint[]? Rejoin = null, int CompletedActions = 0, long WaitUntilMs = 0,
    long PoseMs = 0, bool Mounted = false, bool Flying = false);

public sealed record RunView(
    long RunId, RunState State, string Plugin, string RouteId, string RouteName, int GoalCount,
    int Round, int Rounds, Job[] Queue, ProgressView Live, TrackPoint[] Measured, long MeasuredCount, FlowProgress? Workflow);

public sealed class RunContext
{
    private readonly Lock _gate = new();
    private readonly Queue<TrackPoint> _track = new(256);
    private long _measuredCount;
    private long _lastFixFrame = -1;
    private readonly Action<long, InputAction> _dispatch;
    private WorldPoint? _saved;
    private long _lease;
    private ProgressView _current = new("task.starting");
    private long _lastStatusAt;

    internal RunContext(long id, RunJournal journal, RecentLog log, Action<long, InputAction> dispatch)
    {
        Id = id;
        Journal = journal;
        Log = log;
        _dispatch = dispatch;
    }

    public long Id { get; }
    public RunJournal Journal { get; }
    public RecentLog Log { get; }
    public ProgressView Live => Volatile.Read(ref _current);
    public long NowMs => Environment.TickCount64;

    internal string Plugin { get; init; } = "";
    internal string Summary { get; private set; } = "";
    internal readonly HashSet<string> Warnings = [];
    public void Describe(string key) => Summary = key;
    public void Warn(string key) => Warnings.Add(key);
    internal readonly Dictionary<string, object> Submitted = new();
    public void Submit(PluginSpec spec, OutputField field, object value)
    {
        if (spec.Id != Plugin || OutputField.Common.Any(f => f.Key == field.Key) || !spec.Extra.Contains(field) || !field.Accepts(value)) throw new DataError("wf.invalidVariable");
        Submitted[field.Key] = value;
    }

    internal void Bind(long lease) => _lease = lease;
    internal long CaptureId { get; set; }
    internal long CapturedMs { get; set; }
    internal long FrameSequence { get; set; }
    // Record a specific failure, independent of transient UI statuses or the next route's logs.
    public string FailureReason { get; private set; } = "";
    public void Fail(string key, string detail = "")
    {
        FailureReason = key;
        Log.Add(key, detail);
    }

    public StepResult Unavailable(string key, string detail = "")
    {
        Fail(key, detail);
        return StepResult.Unavailable;
    }

    public long LastCommandFrame { get; private set; } = -1;

    public void Send(InputAction action)
    {
        if (action.Kind is not (InputKind.ReleaseAll or InputKind.Release)) LastCommandFrame = FrameSequence;
        _dispatch(_lease, action with { CaptureId = CaptureId });
    }
    public void Release() => Send(new(InputKind.ReleaseAll));

    public void Update(ProgressView value)
    {
        if (value.Status != _current.Status && NowMs - _lastStatusAt >= 250)
        {
            Log.Add(value.Status);
            _lastStatusAt = NowMs;
        }
        Volatile.Write(ref _current, value);
    }

    public void Status(string key)
    {
        if (_current.Status != key) Update(_current with { Status = key });
    }

    public void Measure(WorldPoint position, double score, ProgressView? observation = null)
    {
        Update((observation ?? Live) with { Pose = position, PoseMs = CapturedMs, Confidence = score });
        _lastFixFrame = FrameSequence;
        AddSample(position, false);
    }

    // A pulse marks a requested refresh at a measured position, never an input acknowledgement.
    public void MarkPulse()
    {
        if (_lastFixFrame == FrameSequence && Live.Pose is { } position) AddSample(position, true);
    }

    private void AddSample(WorldPoint position, bool pulse)
    {
        var point = new TrackPoint(position.X, position.Y, pulse);
        lock (_gate)
        {
            if (!pulse && _track.Count > 0 && _last is { } p && p.DistanceTo(position) < .75) return;
            if (_track.Count == 256) _track.Dequeue();
            _measuredCount++;
            _track.Enqueue(point);
            _last = position;
        }
        if (pulse || _saved == null || _saved.Value.DistanceTo(position) >= 4)
        {
            Journal.Sample(Id, point, _measuredCount);
            _saved = position;
        }
    }

    internal void FlushEndpoint()
    {
        if (_last is { } end && end != _saved) Journal.Sample(Id, new(end.X, end.Y), _measuredCount);
    }

    private WorldPoint? _last;
    internal TrackPoint[] Track(out long count, long knownCount)
    {
        lock (_gate)
        {
            count = _measuredCount;
            return count == knownCount ? [] : _track.ToArray();
        }
    }
}

public sealed partial class Engine : IAsyncDisposable
{
    private readonly Lock _gate = new();
    private readonly Func<Frame?> _acquire;
    private readonly Action<long> _claim;
    private readonly Action<long> _revoke;
    private readonly Action<long, InputAction> _send;
    private readonly RunJournal _journal;
    private readonly RecentLog _log;
    private long _id = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private Task _worker = Task.CompletedTask;
    private CancellationTokenSource? _lifetime;
    private CancellationTokenSource? _pulse;
    private long _lease;
    private RunState _state;
    private RunContext? _run;
    private Job[] _jobs = [];
    private int _index;
    private string _label = "";
    private int _count;
    private int _round;
    private bool _closed;

    public Engine(RunJournal journal, RecentLog log, Func<Frame?> acquire,
        Action<long> claim, Action<long> revoke, Action<long, InputAction> send)
    {
        _journal = journal;
        _log = log;
        _acquire = acquire;
        _claim = claim;
        _revoke = revoke;
        _send = send;
    }

    public bool Active { get { lock (_gate) return _state is RunState.Running or RunState.Paused; } }

    public bool UsesRoute(string id)
    {
        lock (_gate) return !string.IsNullOrEmpty(id) && Active && _jobs.Skip(_flow == null ? _index : 0).Any(j => j.RouteId == id);
    }

    private Job? CurrentJob => _flow is { Phase.Length: > 0 } or { Step.Length: 0 } ? null : _jobs.ElementAtOrDefault(_index);
    public string? ActivePlugin { get { lock (_gate) return Active ? CurrentJob?.Plugin : null; } }

    public RunView View() => View(true, true);

    // Polling consumers can skip the pending queue and unchanged measurement history.
    public RunView View(bool includeQueue, bool includeTrack, long knownCount = -1, long knownRun = -1)
    {
        lock (_gate)
        {
            var job = CurrentJob;
            var live = job == null && _flow != null ? new ProgressView(_flow.Phase == "" ? "task.starting" : _flow.Phase) :
                _run?.Live ?? new();
            if (_state != RunState.Running)
            {
                string key = _state switch
                {
                    RunState.Paused => "task.paused",
                    RunState.Stopped => "task.stopped",
                    RunState.Failed => "task.failed",
                    RunState.Done when _flow?.Skipped > 0 => "task.partial",
                    RunState.Done when live.Status != "task.partial" => "task.done",
                    _ => live.Status
                };
                live = live with { Status = key };
            }
            long count = 0;
            return new(_run?.Id ?? 0, _state, job?.Plugin ?? (_flow == null ? "" : "wait"), job?.RouteId ?? "",
                job == null ? "" : _label, job == null ? 0 : _count,
                _round, job?.Rounds ?? 0, includeQueue && Active && _flow == null ? _jobs[(_index + 1)..] : [],
                live, job == null || !includeTrack ? [] : _run?.Track(out count, _run.Id == knownRun ? knownCount : -1) ?? [], count, _flow);
        }
    }

    // Build and release activities off the UI thread. The next queue cannot overtake a retiring decision.
    public void Start(Job[] jobs, Func<Job, IActivity> create, Workflow? workflow = null, Action? shutdown = null)
    {
        if (jobs.Length > 256 || jobs.Length == 0 && workflow == null) throw new DataError("error.queue");
        FlowProgress? progress = workflow == null ? null :
            new(Guid.NewGuid(), workflow.Plan, workflow.Name, DateTimeOffset.Now, workflow.Validate(jobs.Length));
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            StopLocked();
            var previous = _worker;
            _jobs = jobs.Select(j => j with { Rounds = Math.Clamp(j.Rounds, 1, 999) }).ToArray();
            _index = 0;
            _flow = progress;
            _round = 1;
            _label = "";
            _count = 0;
            _run = null;
            var life = _lifetime = new CancellationTokenSource();
            _pulse = new();
            _state = RunState.Running;
            _log.Add("task.starting");
            var queue = _jobs;
            _worker = Task.Run(async () =>
            {
                await previous.ConfigureAwait(false);
                try
                {
                    if (workflow == null) await ExecuteQueue(queue, life.Token, create);
                    else await ExecuteWorkflow(workflow, queue, create, shutdown, progress!, life.Token);
                }
                catch (OperationCanceledException) when (life.IsCancellationRequested) { }
                catch (Exception ex)
                {
                    lock (_gate)
                    {
                        if (_lifetime != life) return;
                        ReleaseLocked();
                        if (_flow != null) _flow = _flow with { Finished = DateTimeOffset.Now };
                        _state = RunState.Failed;
                        ReportError(ex);
                    }
                }
                finally
                {
                    lock (_gate)
                    {
                        if (_lifetime == life)
                        {
                            _lifetime = null;
                            _pulse?.Dispose();
                            _pulse = null;
                        }
                    }
                    life.Dispose();
                }
            });
        }
    }

    public void Pause()
    {
        lock (_gate)
        {
            if (_state != RunState.Running) return;
            _state = RunState.Paused;
            ReleaseLocked();
            _log.Add("task.paused");
        }
    }

    public void Resume()
    {
        lock (_gate)
        {
            if (_state != RunState.Paused) return;
            _pulse = new();
            _state = RunState.Running;
            _log.Add("task.resumed");
        }
    }

    public void Stop() { lock (_gate) StopLocked(); }

    // Changing the active controls cancels the in-flight observation and all of its queued input.
    public void RefreshControls()
    {
        lock (_gate)
        {
            if (_state != RunState.Running) return;
            ReleaseLocked();
            _pulse = new();
        }
    }

    private void ReleaseLocked()
    {
        if (_lease != 0) _revoke(_lease);
        _lease = 0;
        if (_pulse != null)
        {
            _ = _pulse.CancelAsync();
            _pulse = null;
        }
    }

    private void StopLocked()
    {
        if (!Active) return;
        if (_flow != null) _flow = _flow with { Finished = DateTimeOffset.Now };
        _state = RunState.Stopped;
        ReleaseLocked();
        if (_lifetime != null) _ = _lifetime.CancelAsync();
        _lifetime = null;
        _log.Add("task.stopped");
    }

    private void ReportError(Exception error)
    {
        _log.Add(error is DataError e ? e.Key : "task.exception", error.GetType().Name);
    }

    private async Task<bool> ExecuteQueue(Job[] jobs, CancellationToken lifetime, Func<Job, IActivity> create,
        int first = 0, int? count = null, FlowProgress? flow = null, Action<ModuleLog, bool>? report = null)
    {
        lifetime.ThrowIfCancellationRequested();
        long batch = Interlocked.Increment(ref _id);
        var selection = jobs.AsSpan(first, count ?? jobs.Length).ToArray();
        using var scope = _journal.BeginBatch(batch, selection);
        bool partial = false, completed = false;
        for (int index = first; index < first + (count ?? jobs.Length); index++)
        {
            var job = jobs[index];
            int retry = 0;
            for (int round = 1; round <= job.Rounds;)
            {
                lifetime.ThrowIfCancellationRequested();
                while (Paused(lifetime)) await Task.Delay(70, lifetime).ConfigureAwait(false);
                var run = new RunContext(Interlocked.Increment(ref _id), _journal, _log, _send) { Plugin = job.Plugin };
                lock (_gate)
                {
                    lifetime.ThrowIfCancellationRequested();
                    _run = run;
                    _index = index;
                    _round = round;
                    _label = "";
                    _count = 0;
                }
                var startedAt = DateTimeOffset.UtcNow;
                var slot = new RunSlot(batch, index - first, round, retry);
                long start = run.NowMs;
                string result = "task.stopped";
                bool began = false;
                int limit = 0, goalCount = 0;
                try
                {
                    using var activity = create(job with { Resume = round == 1 && retry == 0 && job.Resume });
                    limit = Math.Clamp(activity.RetryLimit, 0, 5);
                    lock (_gate)
                    {
                        lifetime.ThrowIfCancellationRequested();
                        _label = activity.Label;
                        _count = goalCount = activity.Count;
                    }
                    _journal.Begin(run.Id, job.Plugin, activity.Label, activity.Count, job.RouteId, activity.MapId, slot);
                    began = true;
                    StepResult outcome;
                    try { outcome = await ExecuteRound(activity, run, lifetime).ConfigureAwait(false); }
                    finally
                    {
                        // Revoke before the activity drains any outstanding review work.
                        lock (_gate)
                        {
                            if (_run == run && _lease != 0)
                            {
                                _revoke(_lease);
                                _lease = 0;
                            }
                        }
                    }
                    result = outcome switch
                    {
                        StepResult.Done => "task.done",
                        StepResult.Partial => "task.partial",
                        _ => "task.unavailable"
                    };
                }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    if (!began) _journal.Begin(run.Id, job.Plugin, job.RouteId, 0, job.RouteId, job.Plan?.MapId ?? "", slot);
                    run.Fail(ex is DataError problem ? problem.Key : "task.exception");
                    result = "task.failed";
                }
                finally
                {
                    run.FlushEndpoint();
                    long elapsed = run.NowMs - start;
                    bool ok = result == "task.done";
                    var values = ok || result == "task.partial" ? run.Submitted : new Dictionary<string, object>();
                    values["completed"] = ok;
                    values["status"] = result;
                    values["duration"] = (int)Math.Ceiling(elapsed / 1000d);
                    values["count"] = run.Live.GoalIndex;
                    if (began) values["total"] = goalCount;
                    if (!ok && run.FailureReason.Length > 0) values["error"] = run.FailureReason;
                    var entry = new ModuleLog(run.Id, flow?.Id, flow?.Step ?? "", flow?.Round ?? 1,
                        flow?.Repeat ?? 1, job.Plugin, job.Category, job.RouteId, round, retry, startedAt,
                        DateTimeOffset.UtcNow, elapsed, result, ok ? "" : run.FailureReason, values,
                        run.Summary.Length == 0 ? result : run.Summary, [.. run.Warnings]);
                    _journal.RecordModule(entry);
                    report?.Invoke(entry, retry < limit && result is "task.failed" or "task.unavailable");
                    _journal.Finish(run.Id, result, run.Live.GoalIndex, elapsed,
                        result is "task.unavailable" or "task.failed" or "task.partial" ? run.FailureReason : "");
                    _log.Add(result);
                }
                if (result is "task.failed" or "task.unavailable")
                {
                    if (retry >= limit)
                    {
                        partial = true;
                        if (count != null) return false;
                        if (limit > 0) _log.Add("task.exhausted", _label);
                        break;
                    }
                    // Each attempt owns a new input lease, journal row and map session.
                    _log.Add("task.retry", $"{_label} · {++retry}/{limit}");
                    await Task.Delay(600, lifetime).ConfigureAwait(false);
                    continue;
                }
                completed = true;
                if (count != null && result == "task.partial") return false;
                partial |= result == "task.partial";
                retry = 0;
                round++;
            }
        }
        if (count != null) return true;
        lock (_gate)
        {
            lifetime.ThrowIfCancellationRequested();
            _state = completed ? RunState.Done : RunState.Failed;
            if (partial) _run?.Status("task.partial");
            return completed;
        }
    }

    private bool Paused(CancellationToken lifetime)
    {
        lock (_gate)
        {
            lifetime.ThrowIfCancellationRequested();
            return _state == RunState.Paused;
        }
    }

    private async Task<StepResult> ExecuteRound(IActivity activity, RunContext run, CancellationToken lifetime)
    {
        int consecutiveErrors = 0;
        bool reset = false, claimed = false;
        while (true)
        {
            while (Paused(lifetime)) await Task.Delay(70, lifetime).ConfigureAwait(false);
            CancellationToken pulse;
            lock (_gate)
            {
                lifetime.ThrowIfCancellationRequested();
                if (_pulse == null) continue;
                if (_lease == 0)
                {
                    _lease = Interlocked.Increment(ref _id);
                    reset |= claimed;
                    claimed = true;
                    _claim(_lease);
                    run.Bind(_lease);
                }
                pulse = _pulse.Token;
            }
            try
            {
                if (reset)
                {
                    activity.Reset();
                    reset = false;
                }
                int wait;
                using (var frame = _acquire())
                {
                    run.CaptureId = frame?.CaptureId ?? 0;
                    run.FrameSequence = frame?.Sequence ?? -1;
                    run.CapturedMs = frame?.CapturedMs ?? 0;
                    var result = await activity.AdvanceAsync(frame, run, pulse).ConfigureAwait(false);
                    pulse.ThrowIfCancellationRequested();
                    consecutiveErrors = 0;
                    if (result == StepResult.Review) Pause();
                    else if (result != StepResult.Continue) return result;
                    wait = frame == null ? 150 : 38;
                }
                await Task.Delay(wait, pulse).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (pulse.IsCancellationRequested)
            {
                lifetime.ThrowIfCancellationRequested();
                reset = true;
            }
            catch (Exception ex)
            {
                run.Release();
                if (++consecutiveErrors >= 3)
                {
                    run.Fail(ex is DataError problem ? problem.Key : "task.exception");
                    return StepResult.Unavailable;
                }
                ReportError(ex);
                run.Status("task.recovering");
                reset = true;
                await Task.Delay(350, lifetime).ConfigureAwait(false);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task worker;
        lock (_gate)
        {
            _closed = true;
            StopLocked();
            worker = _worker;
        }
        await worker.ConfigureAwait(false);
    }
}
