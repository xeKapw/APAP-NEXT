namespace Apap.Games.AzurPromilia.Vision;

public readonly record struct BossReading(int Dots, double? Ratio)
{
    internal const int Left = 651, Right = 1271, Top = 92, Bottom = 103;

    // EnemyBars estimates the full slot from height. Only the left edge and
    // visible fill can be compared to the native reading in 1080p coordinates.
    internal bool MatchesFill(double left, double y, int width) =>
        Ratio is > 0 && y is >= Top and <= Bottom && Math.Abs(left - Left) <= 8 &&
        Math.Abs(left + width - (Left + Ratio.Value * (Right - Left))) <= 8;
}

public static class BossOutcome
{
    // A single-bar boss has no pips. A positive reading still belongs to
    // the current encounter when the generic enemy contour gets too short.
    public static bool Continues(BossReading? bar, bool fought, bool locked) =>
        fought && bar is { Ratio: > 0 } hp && (hp.Dots > 0 || locked);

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
            (Terminal(dots, fraction) || checkedLock && dots is 0 or 1);
    }
}

// Once extra bars have been seen, losing pips during the old bar's last
// hit is ambiguous. Require a refill before trusting a low final bar.
public struct BossPhase
{
    private double? _lastMulti;
    public bool AwaitingRefill { get; private set; }

    public void Observe(int dots, double? ratio)
    {
        if (dots >= 2)
        {
            AwaitingRefill = true;
            // A pip-only frame must not erase the last measured fill.
            if (ratio.HasValue) _lastMulti = ratio;
        }
        // Losing a pip plus a few brighter columns is not a refill.
        else if (AwaitingRefill && ratio is > .25 and <= 1 &&
            (dots == 1 && (_lastMulti is double previous ? ratio - previous >= .25 : ratio > .5) ||
             dots == 0 && _lastMulti is < .15 && ratio > .5))
            this = default;
    }
}

// S only has the observation window provided by its own residual probes.
// No extra turns or lock checks are scheduled to rescue an ambiguous result.
public struct ShinyBossEvidence
{
    private long _seen, _sample;
    private bool _unlocked, _fought;
    private int _dots;
    private double _ratio;
    private BossReviewClock _clock;
    private BossPhase _phase;
    public bool Pending { get; private set; }

    // The fixed strip can establish a phase even while an add is selected.
    // Only a new visit or session reset forgets that the boss had multiple bars.
    public void BreakObservation(BossReading? visible = null)
    {
        var phase = _phase;
        if (visible is { } hp) phase.Observe(hp.Dots, hp.Ratio);
        this = default;
        _phase = phase;
    }

    public void Read(long at, int dots, double? ratio, bool fighting, bool locked)
    {
        // The generic combat contour disappears below 110 pixels. Keep its
        // evidence only across consecutive locked readings of this same bar.
        bool continued = _fought && at > _sample && at - _sample <= 1200 &&
            dots == _dots && ratio <= _ratio;
        _phase.Observe(dots, ratio);
        _clock = default;
        _fought = _unlocked = Pending = false;
        if (!locked || ratio == null || !(fighting || continued)) return;
        _fought = true;
        Pending = !_phase.AwaitingRefill && BossOutcome.Terminal(dots, ratio);
        _seen = _sample = at;
        _dots = dots;
        _ratio = ratio.Value;
    }

    public void Missing(long at, bool fighting, bool locked, bool combo)
    {
        _fought = false;
        if (!Pending || at <= _sample) return;
        if (locked && _unlocked || at - _sample > 1200 || at - _seen >= BossOutcome.ClearTime(_dots, _ratio) + 3800)
        {
            BreakObservation();
            return;
        }
        _unlocked |= !locked;
        _clock.Advance(at - _sample, true, fighting, locked, combo);
        _sample = at;
    }

    public readonly bool Confirmed(long at, int probes, bool sawStar) =>
        Pending && at == _sample && probes == 3 && !sawStar &&
        BossOutcome.MayReview(_dots, _ratio, true, true, false, _clock.ClearMs);
}

public struct PartyEvidence
{
    public static bool Recovered(double first, double second, double third) =>
        Mask(first, second, third, .20) != 0;

    private int _known;
    private int _pending;
    private long _firstSample, _firstAt;
    public readonly bool CheckingPartial => _pending != 0;
    public int Fallen { get; private set; }
    public readonly bool Alive => _known != Fallen;
    public static bool RecoveredSlots(int slots, double first, double second, double third) =>
        slots != 0 && (slots & Mask(first, second, third, .20)) == slots;

    public readonly bool Partial(int count) => count is 1 or 2 && Alive &&
        System.Numerics.BitOperations.PopCount((uint)Fallen) >= count;

    public void CancelPartial() => _pending = 0;

    public bool ConfirmPartial(int count, long sample, long at)
    {
        if (!Partial(count))
        {
            CancelPartial();
            return false;
        }
        if (_pending != Fallen)
        {
            (_pending, _firstSample, _firstAt) = (Fallen, sample, at);
            return false;
        }
        if (sample <= _firstSample || at - _firstAt < 320) return false;
        CancelPartial();
        return true;
    }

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
    internal const int ComboHoldMs = 1800;
    private bool _visible;
    private long _comboHoldMs;
    public long ClearMs { get; private set; }

    public void Advance(long elapsed, bool visible, bool fighting, bool locked = false, bool combo = false)
    {
        _comboHoldMs = combo ? ComboHoldMs : Math.Max(0, _comboHoldMs - Math.Max(0, elapsed));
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
