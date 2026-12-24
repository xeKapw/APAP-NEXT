using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Plugins.Rewards;

public sealed class Rewards(GameSession game, string category) : IActivity
{
    public static readonly PluginSpec Spec = new("rewards", "task.rewards", "1.0.0", ["category", "rounds"], OutputField.Result);
    public static bool Accepts(Job job) => string.IsNullOrEmpty(job.RouteId) && job.Category is "daily" or "mail";
    private readonly string _page = category == "mail" ? "ap.mail" : "ap.daily";
    private long _claimedAt;
    private int _clicks;
    private long _openedAt;
    private int _continuity;
    private string? _result;
    public string Label => _page;
    public int Count => 1;

    public void Reset(long releasedAt)
    {
        game.Reset();
        _claimedAt = _openedAt = 0;
    }

    public async ValueTask<StepResult> AdvanceAsync(Frame? frame, RunContext run, CancellationToken cancel)
    {
        var scene = await game.ObserveAsync(frame, run, cancel, awaitingReward: _claimedAt != 0).ConfigureAwait(false);
        if (_continuity != game.Discontinuity)
        {
            _continuity = game.Discontinuity;
            _claimedAt = _openedAt = 0;
        }
        if (game.BlockedReason is { } blocked)
        {
            run.Fail(blocked);
            return _result == null ? StepResult.Unavailable : StepResult.Partial;
        }
        if (scene == null) return StepResult.Continue;
        if (_result != null)
        {
            var back = game.Navigation.Go(game, scene, "ap.world", run);
            if (back == NavigationState.Unavailable)
            {
                run.Fail("nav.unavailable");
                return StepResult.Partial;
            }
            return back == NavigationState.Waiting ? StepResult.Continue : StepResult.Done;
        }

        if (_claimedAt != 0)
        {
            if (scene.Overlay == "ap.settlement")
            {
                Confirm(run, "reward.received");
                return StepResult.Continue;
            }
            if (scene.Page != _page && run.NowMs - _claimedAt < 2400)
            {
                run.Status("reward.settling");
                return StepResult.Continue;
            }
        }
        var state = game.Navigation.Go(game, scene, _page, run);
        if (state == NavigationState.Unavailable) return run.Unavailable("nav.unavailable");
        if (state != NavigationState.Ready) return StepResult.Continue;
        // A list may include both claimable and completed rows. A validated button takes priority.
        bool canClaim = scene.Hits.ContainsKey("claim");
        if (!canClaim && (scene.Hits.ContainsKey("claimed") || scene.Hits.ContainsKey("empty")))
        {
            Confirm(run, _claimedAt != 0 ? "reward.received" : "reward.none");
            return StepResult.Continue;
        }
        if (!canClaim && scene.Hits.ContainsKey("unavailable"))
            return run.Unavailable("reward.unavailable");
        if (_openedAt == 0) _openedAt = run.NowMs;
        if (_claimedAt != 0 && run.NowMs - _claimedAt < 1700) return StepResult.Continue;
        if (_clicks < 4 && game.Click(run, scene, "claim", 350))
        {
            _clicks++;
            _claimedAt = run.NowMs;
            run.Stage(run.Live with { Status = "reward.check" }, $"page={_page} attempt={_clicks}");
            return StepResult.Continue;
        }
        if (run.NowMs - _openedAt < 8000) return StepResult.Continue;
        return run.Unavailable("reward.noResult");
    }

    private void Confirm(RunContext run, string result)
    {
        run.Describe(result);
        run.Submit(Spec, OutputField.Result, result);
        _result = result;
        _claimedAt = 0;
        run.Journal.RecordCycle(_page, GameDay.Today, result, replaceExisting: result == "reward.received");
        run.Stage(run.Live with { GoalIndex = 1, Status = result, CompletedActions = result == "reward.received" ? 1 : 0 }, $"page={_page}");
    }

    public void Dispose() => game.Dispose();
}
