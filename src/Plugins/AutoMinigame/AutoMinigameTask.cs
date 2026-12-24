using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Minigames;

namespace Apap.Plugins.AutoMinigame;

/// <summary>One detected minigame round: observe the shared frame, act, then confirm the interface left.</summary>
public sealed partial class AutoMinigameTask(GameSession game, Job job) : IActivity
{
    public static readonly string[] Modes = ["jenga", "rhythm", "treasure", "kibo"];
    public static readonly PluginSpec Spec = new("minigame", "task.minigame", "1.0.0",
        ["minigames", "minigameSeconds", "inputDelayMs", "rounds"]);

    public static bool Accepts(Job job) => string.IsNullOrEmpty(job.RouteId) && !job.Resume && !job.Loop &&
        job.Minigames is { Length: > 0 and <= 4 } modes &&
        modes.Distinct(StringComparer.Ordinal).Count() == modes.Length &&
        modes.All(mode => Modes.Contains(mode, StringComparer.Ordinal)) &&
        job.MinigameSeconds is >= 1 and <= 3600 && job.InputDelayMs is >= 0 and <= 150;

    private readonly HashSet<string> _enabled = [.. job.Minigames!];
    private long _deadline;
    private string? _active;

    public string Label => "ap.minigame";
    public int Count => 1;

    public void Reset(long releasedAt)
    {
        game.Reset();
        _deadline = 0;
        _active = null;
        ResetJenga(); ResetRhythm(); ResetTreasure(); ResetKibo();
    }

    public async ValueTask<StepResult> AdvanceAsync(Frame? frame, RunContext run, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (_deadline == 0) _deadline = run.NowMs + job.MinigameSeconds * 1000L;
        if (frame == null)
        {
            run.Status("minigame.waitingFrame");
            return run.NowMs > _deadline ? run.Unavailable("minigame.timeout") : StepResult.Continue;
        }
        if (_active == null)
        {
            _active = Detect(frame);
            if (_active == null)
            {
                run.Status("minigame.searching");
                return run.NowMs > _deadline ? run.Unavailable("minigame.timeout") : StepResult.Continue;
            }
            run.Status("minigame." + _active);
        }
        var result = _active switch
        {
            "jenga" => await PlayJengaAsync(frame, run, cancel).ConfigureAwait(false),
            "rhythm" => await PlayRhythmAsync(frame, run, cancel).ConfigureAwait(false),
            "treasure" => await PlayTreasureAsync(frame, run, cancel).ConfigureAwait(false),
            _ => await PlayKiboAsync(frame, run, cancel).ConfigureAwait(false)
        };
        if (result != StepResult.Continue) return result;
        return run.NowMs > _deadline ? run.Unavailable("minigame.timeout") : StepResult.Continue;
    }

    private string? Detect(Frame frame)
    {
        if (_enabled.Contains("jenga") && game.Minigames.Jenga.IsActive(frame)) return "jenga";
        if (_enabled.Contains("rhythm") && game.Minigames.Rhythm.Read(frame).Active) return "rhythm";
        if (_enabled.Contains("treasure") && game.Minigames.Treasure.Read(frame).Visible) return "treasure";
        if (_enabled.Contains("kibo") && game.Minigames.Kibo.ResetButton(frame) != null &&
            game.Minigames.Kibo.Read(frame) is { Panel: not null, Count: > 0 }) return "kibo";
        return null;
    }

    private static bool SameCells(Dictionary<(int Col, int Row), int> a, Dictionary<(int Col, int Row), int> b) =>
        a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out int value) && value == p.Value);

    private static Pixel Scale(Pixel point, Frame frame) =>
        new((int)Math.Round(point.X * frame.Width / 1920d), (int)Math.Round(point.Y * frame.Height / 1080d));

    private string Key(string semantic) => game.Settings.Bindings.GetValueOrDefault(semantic, semantic);

    public void Dispose() { }
}
