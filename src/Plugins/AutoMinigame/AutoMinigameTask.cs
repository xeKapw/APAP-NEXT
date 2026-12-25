using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Games.AzurPromilia.Minigames;

namespace Apap.Plugins.AutoMinigame;

/// <summary>One detected minigame round: observe the shared frame, act, then confirm the interface left.</summary>
public sealed class AutoMinigameTask(GameSession game, Job job) : IActivity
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

    private long _lastJengaAt, _lastJengaDrop, _jengaMissingSince;
    private double _lastJengaX, _jengaVelocity;

    private long _rhythmLastHit, _rhythmInactiveSince;
    private string _rhythmLastColor = "";

    private enum TreasurePhase { Search, Calibrate, Unlock, Complete }
    private TreasurePhase _treasure = TreasurePhase.Search;
    private List<MinigameBand> _calibration = [], _treasureActive = [], _calibPrevious = [];
    private int _calibStreak;
    private long _calibStarted, _completionSince, _lastTreasureClick, _treasureLastSeen;

    private List<((int Col, int Row) First, (int Col, int Row) Second, int Turns)> _kiboPlan = [];
    private Dictionary<(int Col, int Row), int> _kiboExpected = [];
    private string _kiboSignature = "";
    private long _kiboStableSince, _lastKiboClick, _kiboMissingSince;
    private int _kiboResets;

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
            "jenga" => PlayJenga(frame, run),
            "rhythm" => PlayRhythm(frame, run),
            "treasure" => PlayTreasure(frame, run),
            _ => PlayKibo(frame, run)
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
            game.Minigames.Kibo.Read(frame) is { Count: > 0 }) return "kibo";
        return null;
    }

    private StepResult PlayJenga(Frame frame, RunContext run)
    {
        long now = run.NowMs;
        bool active = game.Minigames.Jenga.IsActive(frame);
        if (!active)
        {
            _jengaMissingSince = _jengaMissingSince == 0 ? now : _jengaMissingSince;
            if (now - _jengaMissingSince >= 3000) return StepResult.Done;
        }
        else _jengaMissingSince = 0;
        var observation = game.Minigames.Jenga.Detect(frame);
        if (observation == null)
        {
            // The active HUD is reliable even when the simplified template detector misses a moving totem.
            // Keep the original timing action alive instead of silently leaving the game.
            if (active && now - _lastJengaDrop >= 1200)
            {
                run.Send(new InputAction(InputKind.Tap, Key("interact"), 60));
                _lastJengaDrop = now;
            }
            return StepResult.Continue;
        }
        if (_lastJengaAt > 0)
        {
            double dt = (now - _lastJengaAt) / 1000d;
            if (dt is >= 0.005 and <= 0.25) _jengaVelocity = (observation.Carried.X - _lastJengaX) / dt;
        }
        _lastJengaAt = now; _lastJengaX = observation.Carried.X;
        if (now - _lastJengaDrop < 900) return StepResult.Continue;
        double dx = observation.Tower.X - observation.Carried.X;
        double turns = Math.Abs(_jengaVelocity) > 30 ? dx / _jengaVelocity : double.NaN;
        bool aligned = Math.Abs(dx) < Math.Max(32, observation.Carried.Width * 0.35);
        bool crossing = turns is >= 0 and <= 0.12;
        if (aligned || crossing)
        {
            run.Send(new InputAction(InputKind.Tap, Key("interact"), 60));
            _lastJengaDrop = now;
        }
        else if (now - _lastJengaDrop >= 1500)
        {
            // Keep acting while the HUD is active; a missed template observation must not turn the
            // automatic helper into a no-op.
            run.Send(new InputAction(InputKind.Tap, Key("interact"), 60));
            _lastJengaDrop = now;
        }
        return StepResult.Continue;
    }

    private StepResult PlayRhythm(Frame frame, RunContext run)
    {
        long now = run.NowMs;
        var read = game.Minigames.Rhythm.Read(frame);
        if (!read.Active)
        {
            _rhythmInactiveSince = _rhythmInactiveSince == 0 ? now : _rhythmInactiveSince;
            if (now - _rhythmInactiveSince >= 2500) return StepResult.Done;
        }
        else _rhythmInactiveSince = 0;
        const double speed = 720;
        double lead = Math.Clamp(job.InputDelayMs / 1000d, 0, 0.15) + 0.04;
        var due = read.Notes.Where(n => n.Head >= RhythmVision.JudgeX - 45 &&
            n.Head <= RhythmVision.JudgeX + speed * lead).OrderBy(n => n.Head).FirstOrDefault();
        if (due == null || now - _rhythmLastHit < 90 || due.Color == _rhythmLastColor && now - _rhythmLastHit < 140)
            return StepResult.Continue;
        string[] keys = due.Purple ? [Key("left"), Key("right")] : [due.Blue ? Key("left") : Key("right")];
        int duration = due.Long ? (int)Math.Clamp((due.Tail - RhythmVision.JudgeX) / speed * 1000, 80, 3000) : 0;
        foreach (string key in keys)
            run.Send(duration > 0 ? new InputAction(InputKind.Hold, key, duration) : new InputAction(InputKind.Tap, key, 60));
        _rhythmLastHit = now; _rhythmLastColor = due.Color;
        return StepResult.Continue;
    }

    private StepResult PlayTreasure(Frame frame, RunContext run)
    {
        long now = run.NowMs;
        var read = game.Minigames.Treasure.Read(frame);
        if (read.Visible || read.Bands.Count > 0) _treasureLastSeen = now;
        if (_treasure == TreasurePhase.Search)
        {
            if (!read.Visible) return now - _treasureLastSeen >= 1800 ? StepResult.Done : StepResult.Continue;
            _treasure = TreasurePhase.Calibrate;
            _calibration = []; _calibPrevious = []; _calibStreak = 0; _calibStarted = now;
            run.Status("minigame.treasure.calibrate");
            return StepResult.Continue;
        }
        if (_treasure == TreasurePhase.Calibrate)
        {
            if (now - _calibStarted > 8000)
            {
                _treasure = TreasurePhase.Search;
                return StepResult.Continue;
            }
            if (read.Bands.Count == 0) { _calibStreak = 0; _calibPrevious = []; return StepResult.Continue; }
            bool same = _calibPrevious.Count == read.Bands.Count && _calibPrevious.Zip(read.Bands)
                .All(p => Math.Abs(p.First.Y - p.Second.Y) <= 3 && Math.Abs(p.First.Height - p.Second.Height) <= 3 &&
                    Math.Abs(p.First.X - p.Second.X) <= 3);
            if (same) _calibStreak++; else { _calibPrevious = read.Bands; _calibStreak = 1; }
            if (_calibStreak >= 5)
            {
                _calibration = [.. read.Bands]; _treasureActive = [.. read.Bands];
                _treasure = TreasurePhase.Unlock;
                run.Status("minigame.treasure.unlock");
            }
            return StepResult.Continue;
        }
        if (_treasure == TreasurePhase.Unlock)
        {
            _treasureActive.RemoveAll(band =>
            {
                int index = read.Bands.FindIndex(b => Math.Abs(b.Y - band.Y) <= 8 && Math.Abs(b.Height - band.Height) <= 8);
                return index < 0 || read.Presence[index] < 0.15;
            });
            if (_treasureActive.Count == 0)
            {
                _treasure = TreasurePhase.Complete; _completionSince = now;
                run.Status("minigame.treasure.complete");
                return StepResult.Continue;
            }
            if (read.Key is { } key)
            {
                var target = _treasureActive.FirstOrDefault(b => b.Y <= key.Center.Y && key.Center.Y <= b.Y + b.Height);
                if (target.Width > 0 && now - _lastTreasureClick >= 250)
                {
                    run.Send(new InputAction(InputKind.Click, From: Scale(target.Center, frame)));
                    _lastTreasureClick = now;
                }
            }
            return StepResult.Continue;
        }
        if (read.Bands.Count > 0)
        {
            _treasureActive = [.. read.Bands]; _treasure = TreasurePhase.Unlock;
            return StepResult.Continue;
        }
        if (_completionSince == 0) _completionSince = now;
        return now - _completionSince >= 2500 || !read.Visible && now - _completionSince >= 800
            ? StepResult.Done : StepResult.Continue;
    }

    private StepResult PlayKibo(Frame frame, RunContext run)
    {
        long now = run.NowMs;
        var board = game.Minigames.Kibo.Read(frame);
        if (board == null || board.Count == 0)
        {
            _kiboMissingSince = _kiboMissingSince == 0 ? now : _kiboMissingSince;
            return now - _kiboMissingSince >= 1500 ? StepResult.Done : StepResult.Continue;
        }
        _kiboMissingSince = 0;
        string signature = string.Join(",", board.Cells.OrderBy(p => p.Key).Select(p => $"{p.Key}:{p.Value}")) +
            $"/{board.Selected}";
        if (signature != _kiboSignature)
        {
            _kiboSignature = signature; _kiboStableSince = now;
            return StepResult.Continue;
        }
        if (now - _kiboStableSince < 80) return StepResult.Continue;
        var counts = KiboPairSolver.TypeCounts(board.Cells);
        bool complete = counts.Count > 0 && board.UnknownCount == 0 && counts.Values.All(n => n % 2 == 0);
        if (board.Count % 2 == 1 || board.UnknownCount > board.Count * 0.35)
            return now - _kiboStableSince >= 3000 ? run.Unavailable("minigame.kiboIncomplete") : StepResult.Continue;
        if (_kiboPlan.Count > 0 && !SameCells(board.Cells, _kiboExpected))
        {
            var first = _kiboPlan[0];
            var without = _kiboExpected.Where(p => p.Key != first.First && p.Key != first.Second)
                .ToDictionary(p => p.Key, p => p.Value);
            if (SameCells(board.Cells, without)) _kiboPlan.RemoveAt(0);
            else _kiboPlan.Clear();
        }
        if (_kiboPlan.Count == 0) _kiboPlan = KiboPairSolver.PlanAll(board.Cells, board.Bounds());
        _kiboExpected = new(board.Cells);
        if (_kiboPlan.Count > 0)
        {
            var move = _kiboPlan[0];
            if (KiboPairSolver.ConnectTurns(board.Cells, move.First, move.Second, board.Bounds()) == null)
            {
                _kiboPlan.Clear(); return StepResult.Continue;
            }
            if (now - _lastKiboClick < 200) return StepResult.Continue;
            var target = board.Selected == move.First ? move.Second : move.First;
            if (!board.Boxes.TryGetValue(target, out var box)) return StepResult.Continue;
            var point = new Pixel((int)Math.Round(box.Center.X * frame.Width / 1920d),
                (int)Math.Round(box.Center.Y * frame.Height / (double)Math.Max(1, board.ReferenceHeight)));
            run.Send(new InputAction(InputKind.Click, From: point));
            _lastKiboClick = now;
            return StepResult.Continue;
        }
        if (now - _kiboStableSince < 2400) return StepResult.Continue;
        if (!complete || board.Selected != null || _kiboResets >= 5)
            return run.Unavailable("minigame.kiboNoMoves");
        if (now - _lastKiboClick < 800) return StepResult.Continue;
        var reset = game.Minigames.Kibo.ResetButton(frame);
        if (reset == null) return StepResult.Continue;
        run.Send(new InputAction(InputKind.Click, From: Scale(reset.Value, frame)));
        _lastKiboClick = now; _kiboResets++;
        _kiboPlan.Clear(); _kiboExpected.Clear(); _kiboSignature = "";
        return StepResult.Continue;
    }

    private static bool SameCells(Dictionary<(int Col, int Row), int> a, Dictionary<(int Col, int Row), int> b) =>
        a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out int value) && value == p.Value);

    private static Pixel Scale(Pixel point, Frame frame) =>
        new((int)Math.Round(point.X * frame.Width / 1920d), (int)Math.Round(point.Y * frame.Height / 1080d));

    private string Key(string semantic) => game.Settings.Bindings.GetValueOrDefault(semantic, semantic);

    private void ResetJenga() { _lastJengaAt = _lastJengaDrop = _jengaMissingSince = 0; _lastJengaX = _jengaVelocity = 0; }
    private void ResetRhythm() { _rhythmLastHit = _rhythmInactiveSince = 0; _rhythmLastColor = ""; }
    private void ResetTreasure()
    {
        _treasure = TreasurePhase.Search; _calibration.Clear(); _treasureActive.Clear(); _calibPrevious.Clear();
        _calibStreak = 0; _calibStarted = _completionSince = _lastTreasureClick = _treasureLastSeen = 0;
    }
    private void ResetKibo()
    {
        _kiboPlan.Clear(); _kiboExpected.Clear(); _kiboSignature = ""; _kiboStableSince = _lastKiboClick = _kiboMissingSince = 0; _kiboResets = 0;
    }

    public void Dispose() { }
}
