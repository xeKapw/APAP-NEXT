namespace Apap.Games.AzurPromilia.Vision;

public static class BossOutcome
{
    // Only a terminal reading can skip the facing and lock check.
    public static bool Terminal(int dots, double? fraction) =>
        dots is 0 or 1 && fraction is >= 0 and <= .25;

    public static int ClearTime(int dots, double? fraction) =>
        Terminal(dots, fraction) ? 1600 : 3000;

    public static bool MayReview(int dots, double? fraction, bool fought, bool uninterrupted,
        bool inCombat, long missingMs, bool checkedLock = false)
    {
        if (!fought || !uninterrupted || inCombat || fraction is not (>= 0 and <= 1)) return false;
        int required = ClearTime(dots, fraction);
        return missingMs >= required && missingMs < required + 3800 &&
            (Terminal(dots, fraction) || checkedLock && dots is >= 0 and <= 3);
    }
}

public struct PartyEvidence
{
    public static bool Recovered(double first, double second, double third) =>
        Mask(first, second, third, .20) != 0;

    private int _known;
    public int Fallen { get; private set; }
    public readonly bool Alive => _known != Fallen;
    public static bool RecoveredSlots(int slots, double first, double second, double third) =>
        slots != 0 && (slots & Mask(first, second, third, .20)) == slots;

    public readonly bool Partial(int count) => count is 1 or 2 && Alive &&
        System.Numerics.BitOperations.PopCount((uint)Fallen) >= count;

    public bool SuspectWipe(double first, double second, double third)
    {
        _known |= Mask(first, second, third, .08);
        Fallen = _known & ~Mask(first, second, third, .03);
        return _known == 0 ? Mask(first, second, third, .02) == 0 : Fallen == _known;
    }

    private static int Mask(double a, double b, double c, double threshold) =>
        (a > threshold ? 1 : 0) | (b > threshold ? 2 : 0) | (c > threshold ? 4 : 0);
}

public struct BossReviewClock
{
    private bool _visible;
    private long _comboHoldMs;
    public long ClearMs { get; private set; }

    public void Advance(long elapsed, bool visible, bool fighting, bool locked = false, bool combo = false)
    {
        _comboHoldMs = combo ? 1800 : Math.Max(0, _comboHoldMs - Math.Max(0, elapsed));
        if (fighting || locked || _comboHoldMs > 0)
        {
            _visible = false;
            ClearMs = 0;
        }
        else
        {
            if (_visible && visible && elapsed > 0) ClearMs += elapsed;
            _visible = visible;
        }
    }
}
