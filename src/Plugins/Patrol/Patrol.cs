using Apap.Core;
using Apap.Games.AzurPromilia;
using System.Security.Cryptography;
using System.Text.Json;

namespace Apap.Plugins.Patrol;

public sealed class Patrol : IActivity
{
    public static readonly PluginSpec Spec = new("patrol", "task.patrol", "1.0.0", ["routeId", "rounds", "resume"], OutputField.Skipped);
    public static bool Accepts(Job job) => !string.IsNullOrWhiteSpace(job.RouteId);
    private readonly GameSession _game;
    private readonly Route _route;
    private readonly GroundTravel _travel;
    private readonly string _stamp;
    private readonly bool _levelFlight;
    private int _next;
    private int _skipped;
    private bool _targetSet;
    private bool _continuous;
    private WorldPoint? _hint;

    public string Label => _route.Name;
    public string MapId => _route.MapId;
    // Manual starts have no known return point. They require the player's positioning.
    public int RetryLimit => _route.Points[0].Teleport != null ? _game.Settings.RouteRetries : 0;
    public int Count => _route.Points.Length + (_route.Loop && _route.Points.Length > 1 ? 1 : 0);

    public Patrol(GameSession game, AtlasInfo atlas, Route route, RunJournal journal, bool resume, bool levelFlight = false)
    {
        _game = game;
        _levelFlight = levelFlight;
        _route = route;
        _travel = new GroundTravel(game, atlas, route);
        _stamp = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { route, atlas.Id, atlas.Version, atlas.Revision }, JsonFile.Options)));
        if (resume && journal.ReadProgress(_stamp) is { Next: >= 0 } saved && saved.Next < Count)
        {
            _next = saved.Next;
            _skipped = saved.Skipped;
            _hint = saved.LastPosition;
        }
    }

    public void Reset()
    {
        _game.Reset();
        _travel.Reobserve();
        _continuous = false;
    }

    public async ValueTask<StepResult> AdvanceAsync(Frame? frame, RunContext run, CancellationToken cancel)
    {
        if (_game.Locator == null)
        {
            run.Fail("atlas.required");
            return StepResult.Unavailable;
        }
        int current = _next % _route.Points.Length;
        var point = _route.Points[current];
        if (!_targetSet)
        {
            run.Update(run.Live with { GoalIndex = _next, Target = point.Position,
                Prediction = null, Rejoin = null, Status = "patrol.target" });
            var previous = _next == 0 ? null : _route.Points[(_next - 1) % _route.Points.Length];
            if (!Route.GroundLeg(previous, point, _route.Points[0].Layer) &&
                !(_levelFlight && Route.LevelFlightLeg(previous, point, _route.Points[0].Layer)))
            {
                if (_levelFlight) return run.Unavailable("nav.gap");
                run.Fail("nav.gap");
                return Commit(run, false);
            }
            _travel.Target(current, _hint, _continuous, _next + 1 == Count);
            _targetSet = true;
        }
        var arrival = await _travel.AdvanceAsync(frame, run, cancel).ConfigureAwait(false);
        cancel.ThrowIfCancellationRequested();
        if (arrival == Arrival.Approaching) return StepResult.Continue;
        if (arrival == Arrival.Unavailable) return StepResult.Unavailable;
        return Commit(run, arrival == Arrival.Confirmed);
    }

    private StepResult Commit(RunContext run, bool confirmed)
    {
        // An airborne skip was authorized from the current measured leg, not the previous checkpoint.
        _continuous = confirmed || _levelFlight;
        if (_continuous) _hint = run.Live.Pose;
        if (!confirmed) _skipped++;
        _next++;
        _targetSet = false;
        run.Log.Add(confirmed ? "patrol.reached" : "patrol.skipped", _next.ToString());
        run.Update(run.Live with { GoalIndex = _next, Target = null, Prediction = null, Rejoin = null });
        run.Journal.SaveProgress(run.Id, _stamp, new(_next, _skipped, _hint));
        if (_next < Count) return StepResult.Continue;
        run.Submit(Spec, OutputField.Skipped, _skipped);
        if (_skipped > 0) run.Warn("patrol.skipped");
        if (_skipped > 0 && run.FailureReason.Length == 0) run.Fail("patrol.priorSkips");
        if (_skipped == Count) return StepResult.Unavailable;
        return _skipped > 0 ? StepResult.Partial : StepResult.Done;
    }

    public void Dispose() => _game.Dispose();
}
