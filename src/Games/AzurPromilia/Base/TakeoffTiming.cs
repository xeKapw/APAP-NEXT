using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia.Base;

internal static class TakeoffTiming
{
    public const int TapMs = 50;
    public const int HoldMs = 500;
    // Both executors count from key-down; leave 120 ms after release.
    public const int IntervalMs = TapMs + 120;

    // Two taps for double-jump mounts followed by a longer press for hold-to-fly mounts.
    internal static async ValueTask<bool> LaunchAsync(GameSession game, Frame frame, Scene scene,
        RunContext run, CancellationToken token)
    {
        var key = game.Settings.Bindings["jump"];
        for (int press = 0; press < 3; press++)
        {
            if (press != 0) await Task.Delay(IntervalMs, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (!game.IsCurrent(frame) || !game.Foreground) return false;
            game.Act(run, scene, new(InputKind.Tap, key, press == 2 ? HoldMs : TapMs, ForegroundOnly: true), 650);
        }
        return true;
    }
}
