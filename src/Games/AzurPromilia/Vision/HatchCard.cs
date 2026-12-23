using Apap.Core;

namespace Apap.Games.AzurPromilia.Vision;

internal sealed class HatchCard
{
    private long _start = -1;
    private long _lastFrame = -1;
    public int Samples { get; private set; }
    public int Matches { get; private set; }
    public enum Decision { Wait, Allow, Stop }

    public static bool Blocked(string[] lines, string[] terms)
    {
        string text = TextMatch.Compact(string.Concat(lines));
        return terms.Any(term => text.Contains(term, StringComparison.Ordinal));
    }

    public void Reset()
    {
        _start = _lastFrame = -1;
        Samples = Matches = 0;
    }

    // Only a new observation of the prompt can finish the watch.
    public Decision Observe(long now, long frame, bool matched)
    {
        if (Matches >= 3) return Decision.Stop;
        if (Samples > 0 && frame <= _lastFrame) return Decision.Wait;
        if (Samples == 0) _start = now;
        _lastFrame = frame;
        Samples++;
        if (matched && ++Matches >= 3) return Decision.Stop;
        return now - _start >= 1000 ? Decision.Allow : Decision.Wait;
    }
}
