using Apap.Core;
using Apap.Games.AzurPromilia.Minigames;

namespace Apap.Plugins.AutoMinigame;

public sealed partial class AutoMinigameTask
{
    private const long RhythmAbsentMs = 2500;
    private const long RhythmStallMs = 750;
    private const int RhythmHoldMs = 750;
    private const int RhythmRetriggerGapMs = 15;
    private const double FrameBeatSeconds = 0.038;
    private static readonly string[] RhythmKeyOrder = ["a", "d"];

    private RhythmPlayer? _rhythmPlayer;
    private readonly HashSet<string> _rhythmHeldKeys = [];
    private bool _rhythmReleasePending;
    private byte[]? _rhythmLastBand;
    private byte[]? _rhythmStalledBand;
    private long _rhythmBandChangedAt, _rhythmLastCallAt, _rhythmInactiveSince;

    /// <summary>
    /// Port of ok-ap's _play_song. The engine calls this once per fresh frame (~38 ms beat);
    /// deadlines inside this frame's horizon are served here with cancel-aware waits, exactly
    /// like the original per-frame timed-input loop.
    /// </summary>
    private async ValueTask<StepResult> PlayRhythmAsync(Frame frame, RunContext run, CancellationToken cancel)
    {
        try
        {
            cancel.ThrowIfCancellationRequested();
            if (_rhythmReleasePending)
            {
                run.Send(new InputAction(InputKind.ReleaseAll));
                _rhythmHeldKeys.Clear();
                _rhythmReleasePending = false;
            }
            var vision = game.Minigames.Rhythm;
            long entered = run.NowMs;
            // A capture stall longer than the original watcher's 750 ms ends this session.
            if (_rhythmPlayer is not null && entered - _rhythmLastCallAt > RhythmStallMs)
            {
                _rhythmStalledBand = _rhythmLastBand;
                EndRhythmSession(run);
                _rhythmLastCallAt = entered;
                return StepResult.Continue;
            }
            _rhythmLastCallAt = entered;

            if (!vision.IsActive(frame))
            {
                EndRhythmSession(run);
                _rhythmStalledBand = null;
                _rhythmInactiveSince = _rhythmInactiveSince == 0 ? entered : _rhythmInactiveSince;
                return entered - _rhythmInactiveSince >= RhythmAbsentMs ? StepResult.Done : StepResult.Continue;
            }
            _rhythmInactiveSince = 0;

            byte[] band = vision.BandBytes(frame);
            if (_rhythmPlayer is null)
            {
                if (_rhythmStalledBand is not null)
                {
                    if (band.AsSpan().SequenceEqual(_rhythmStalledBand)) return StepResult.Continue;
                    _rhythmStalledBand = null;
                }
                _rhythmPlayer = new RhythmPlayer();
                _rhythmLastBand = null;
                _rhythmBandChangedAt = entered;
            }
            if (_rhythmLastBand is null || !band.AsSpan().SequenceEqual(_rhythmLastBand))
            {
                _rhythmBandChangedAt = entered;
                _rhythmLastBand = band;
            }
            else if (entered - _rhythmBandChangedAt > RhythmStallMs)
            {
                _rhythmStalledBand = band;
                EndRhythmSession(run);
                return StepResult.Continue;
            }

            var notes = vision.Inspect(frame).Notes;
            double inputLead = Math.Clamp(job.InputDelayMs / 1000.0, 0.0, 0.15);
            double tUpdate = run.NowMs / 1000.0;
            double observedAt = frame.CapturedMs > 0 ? frame.CapturedMs / 1000.0 : tUpdate;
            var (keys, hit) = _rhythmPlayer.Update(notes, tUpdate, inputLead, observedAt);
            IReadOnlyList<string> retrigger = hit is null ? Array.Empty<string>() : hit.Keys;
            await SetRhythmKeysAsync(run, keys, retrigger, cancel).ConfigureAwait(false);

            // Original horizon: enough time for the next capture + recognition of the same loop,
            // plus (APAP) the engine's fixed beat before the next frame is acquired.
            double after = run.NowMs / 1000.0;
            double horizon = after + FrameBeatSeconds +
                Math.Clamp(tUpdate - entered / 1000.0 + 0.010, 0.035, 0.25);
            while (run.NowMs < horizon * 1000.0)
            {
                cancel.ThrowIfCancellationRequested();
                double deadline = _rhythmPlayer.NextDeadline(inputLead);
                double now = run.NowMs / 1000.0;
                if (!(deadline <= horizon)) break;
                if (deadline > now)
                {
                    int waitMs = (int)Math.Ceiling((deadline - now) * 1000.0);
                    await Task.Delay(waitMs, cancel).ConfigureAwait(false);
                }
                cancel.ThrowIfCancellationRequested();
                var (nextKeys, nextHit) = _rhythmPlayer.Update([], run.NowMs / 1000.0, inputLead);
                IReadOnlyList<string> nextRetrigger = nextHit is null ? Array.Empty<string>() : nextHit.Keys;
                await SetRhythmKeysAsync(run, nextKeys, nextRetrigger, cancel).ConfigureAwait(false);
            }
            return StepResult.Continue;
        }
        catch
        {
            // Pause/stop cancellation and exceptions both release every held rhythm key first.
            _rhythmHeldKeys.Clear();
            _rhythmPlayer = null;
            _rhythmLastBand = null;
            _rhythmStalledBand = null;
            run.Send(new InputAction(InputKind.ReleaseAll));
            throw;
        }
    }

    /// <summary>
    /// Port of _set_keys without receipt gating: wanted keys are (re)pressed; on APAP a repeated
    /// Hold only extends expiry, so held keys are refreshed and retriggered keys get Release → 15 ms → Hold.
    /// </summary>
    private async ValueTask SetRhythmKeysAsync(RunContext run, IReadOnlyList<string> keys,
        IReadOnlyList<string> retrigger, CancellationToken cancel)
    {
        var wanted = new HashSet<string>(keys, StringComparer.Ordinal);
        bool retriggered = false;
        foreach (string key in RhythmKeyOrder)
        {
            if (!_rhythmHeldKeys.Contains(key)) continue;
            if (!wanted.Contains(key) || retrigger.Contains(key, StringComparer.Ordinal))
            {
                run.Send(new InputAction(InputKind.Release, RhythmPhysicalKey(key)));
                _rhythmHeldKeys.Remove(key);
                if (wanted.Contains(key)) retriggered = true;
            }
        }
        if (retriggered)
        {
            // Keep the key up long enough for the game's input layer to see a new press.
            cancel.ThrowIfCancellationRequested();
            await Task.Delay(RhythmRetriggerGapMs, cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
        }
        foreach (string key in keys)
        {
            cancel.ThrowIfCancellationRequested();
            run.Send(new InputAction(InputKind.Hold, RhythmPhysicalKey(key), RhythmHoldMs));
            _rhythmHeldKeys.Add(key);
        }
    }

    private string RhythmPhysicalKey(string key) => Key(key == "a" ? "left" : "right");

    private void ReleaseRhythmKeys(RunContext run)
    {
        foreach (string key in RhythmKeyOrder)
            if (_rhythmHeldKeys.Remove(key))
                run.Send(new InputAction(InputKind.Release, RhythmPhysicalKey(key)));
    }

    private void EndRhythmSession(RunContext run)
    {
        ReleaseRhythmKeys(run);
        _rhythmPlayer = null;
        _rhythmLastBand = null;
        _rhythmBandChangedAt = 0;
    }

    private void ResetRhythm()
    {
        if (_rhythmHeldKeys.Count > 0) _rhythmReleasePending = true;
        _rhythmHeldKeys.Clear();
        _rhythmPlayer = null;
        _rhythmLastBand = null;
        _rhythmStalledBand = null;
        _rhythmBandChangedAt = _rhythmLastCallAt = _rhythmInactiveSince = 0;
    }
}
