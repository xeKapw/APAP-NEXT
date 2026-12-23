using Apap.Core;
using Apap.Games.AzurPromilia.Base;

namespace Apap.Games.AzurPromilia.Farm;

internal enum TargetState { Visible, Wait, Rescan, Clear }
internal enum MeleeOpening { Leave, Approach, Probe, Finish }
internal enum FightExit { Cleared, NoTarget, Leashed, TimedOut, LostTarget }
internal enum FollowUp { Retry, Residual, Leave }

internal enum LockCorrection { None, Wait, Turn, Press, Miss }
internal enum PullSelection { Ready, Request, Wait, Unconfirmed }
internal enum SpecialProof { None, World, Templates }

// Both sources use minimap offsets in 1080p pixels. An unpaired sighting
// counts as a miss, even when the same background matches on every frame.
internal sealed class SpecialConfirmation
{
    private readonly ConfirmTracker _dual = new(4, 2), _aligned = new(5, 4);
    private (double X, double Y, long At)? _last;
    private long? _sample;

    public SpecialProof Observe(long at, double x, double y, bool dual, bool aligned, FarmPreset? options = null, double score = 0)
    {
        if (at <= _sample) return SpecialProof.None;
        // Filter the same minimap score that appears in the find log. A weak
        // observation still occupies a sample in the confirmation window.
        if (score < (options?.MinimapScore ?? 0)) dual = aligned = false;
        if (options?.RequireWorld == true) aligned = false;
        if (_last is { } last && (at - last.At > 1100 ||
            (dual || aligned) && double.Hypot(x - last.X, y - last.Y) > 18)) Reset();
        _sample = at;
        if (dual || aligned) _last = (x, y, at);
        bool world = _dual.ConfirmCurrent(dual, at, 150);
        bool mini = _aligned.ConfirmCurrent(aligned, at, 180);
        return world ? SpecialProof.World : mini ? SpecialProof.Templates : SpecialProof.None;
    }

    public void Reset()
    {
        _last = null;
        _sample = null;
        _dual.Reset();
        _aligned.Reset();
    }
}

internal enum WalkDecision { Walk, Hold, Unlock, Backoff, Clear, Timeout }

// The middle button toggles. A disappearing marker must not turn a retry
// into a new lock, and a persistent one must never authorize navigation.
internal sealed class WalkingLock
{
    private readonly ConfirmTracker _clear = new(2, 2), _star = new(2, 2);
    private long _sampleAt, _retryAt;
    private bool _reported;
    public long? Since { get; private set; }
    public int Attempts { get; private set; }
    public bool Pending => Since.HasValue;

    public void Reset()
    {
        Since = null;
        Attempts = 0;
        _reported = false;
        _sampleAt = _retryAt = 0;
        _clear.Reset();
        _star.Reset();
    }

    public void Begin(long now)
    {
        Reset();
        Since = _sampleAt = now;
    }

    public void Pressed(long now)
    {
        Since ??= now;
        Attempts++;
        _reported = false;
        _sampleAt = now + 350;
        _retryAt = now + (Attempts switch { 1 => 350, 2 => 1500, 3 => 3000, _ => 5000 });
        _clear.Reset();
        _star.Reset();
    }

    public bool Due(long captured) => captured >= _sampleAt;

    public WalkDecision Observe(long captured, long now, bool star, int timeoutMs)
    {
        if (!Due(captured)) return Pending ? WalkDecision.Hold : WalkDecision.Walk;
        _sampleAt = captured + 100;
        if (!Pending && !star) return WalkDecision.Walk;
        Since ??= now;
        if (_clear.Push(!star))
        {
            Reset();
            return WalkDecision.Clear;
        }
        if (now - Since.Value >= timeoutMs && star) return WalkDecision.Timeout;
        if (!_star.Push(star)) return WalkDecision.Hold;
        if (captured >= _retryAt) return WalkDecision.Unlock;
        // Report the backoff only once per attempt. Keep checking for a clear.
        if (_reported) return WalkDecision.Hold;
        _reported = true;
        return WalkDecision.Backoff;
    }
}

// A middle click toggles the lock. Require a second observation, and check
// again after moving the camera. Only the caller may send the actual input.
internal sealed class BarRelock
{
    private long? _missing;
    private long _turned, _pressed, _retry;
    public bool Awaiting => _pressed != 0;

    public void Reset(bool clearCooldown = false)
    {
        _missing = null;
        _turned = _pressed = 0;
        if (clearCooldown) _retry = 0;
    }

    public LockCorrection Observe(long captured, long now, bool locked, bool floating, bool adjust)
    {
        if (locked) { Reset(); return LockCorrection.None; }
        if (_pressed != 0)
        {
            if (captured < _pressed + 350) return LockCorrection.Wait;
            Reset();
            return LockCorrection.Miss;
        }
        if (!floating || captured < _retry) { Reset(); return LockCorrection.None; }
        _missing ??= captured;
        if (captured - _missing < 100 || captured < _turned + 100) return LockCorrection.Wait;
        if (adjust && _turned == 0) { _turned = now; return LockCorrection.Turn; }
        _pressed = now;
        _retry = now + 3000;
        return LockCorrection.Press;
    }
}

// Coordinates in 1080p reference pixels. Width measures the visible nameplate
// or red fill. Only bars have an estimated TotalWidth.
internal readonly record struct Target(double CenterX, double CenterY, double Score, double Scale, int Width,
    int TotalWidth = 0, bool FixedBar = false, int Height = 0)
{
    // The slot probe cannot acquire a new target on its own. A zero width
    // means the fill was unreadable, never a measured zero health ratio.
    public bool RequiresLock => TotalWidth > 0 && Width < 6;
    public string FillText => Width > 0 ? $"{Width}/{TotalWidth}" : $"?/{TotalWidth}";
    public bool MatchesSlot(double x, double y) => Math.Abs(CenterX - x) <= Math.Max(22, TotalWidth * .25) &&
        CenterY <= y + 12 && y - CenterY <= TotalWidth * 1.8;

    public static Target? LockedBar(ReadOnlySpan<Target> bars, double starX, double starY)
    {
        Target? best = null;
        double distance = double.MaxValue;
        foreach (var candidate in bars)
        {
            // Floating bars sit above the star, allowing a little overlap.
            if (candidate.FixedBar || candidate.CenterY > starY + 12 ||
                candidate.RequiresLock && !candidate.MatchesSlot(starX, starY)) continue;
            double dx = Math.Abs(candidate.CenterX - starX);
            if (dx > Math.Max(95, candidate.TotalWidth) || dx > distance ||
                dx == distance && candidate.TotalWidth <= best?.TotalWidth) continue;
            best = candidate;
            distance = dx;
        }
        return best;
    }
}

// A rounded, unreadable cap is not a health sample. The original measured
// bar is the only anchor: no chaining across a kill or a moving lock.
internal sealed class LastSliver
{
    private Target? _bar;
    private double _starX, _starY;
    private long _at, _next;
    private int _shots;

    public void Reset() => _bar = null;
    public void Remember(long at, Target bar, double x, double y)
    {
        Reset();
        if (bar.FixedBar || !FarmGuard.LowMob(x, y, bar.Width, bar.TotalWidth) ||
            !bar.MatchesSlot(x, y) || bar.Width * 10 > bar.TotalWidth) return;
        (_bar, _starX, _starY, _at, _next, _shots) = (bar, x, y, at, at + 1, 0);
    }

    public bool Pending(long at) => _bar != null && at - _at is > 0 and <= 850 && _shots < 2;

    public bool TryHit(long at, double x, double y, List<Target> tracks)
    {
        if (!Pending(at) || _bar is not { } bar) return false;
        double width = bar.TotalWidth;
        if (double.Hypot(x - _starX, y - _starY) <= width * .45 && FarmGuard.StarRadiusSquared(x, y) <= 1)
        {
            foreach (var track in tracks)
            {
                if (!track.MatchesSlot(x, y) || Math.Abs(track.TotalWidth - width) > width * .18 ||
                    Math.Abs(track.CenterX - x - (bar.CenterX - _starX)) > Math.Max(12, width * .12) ||
                    Math.Abs(track.CenterY - y - (bar.CenterY - _starY)) > Math.Max(16, width * .18)) continue;
                if (at < _next) return false;
                _shots++;
                _next = at + 300;
                return true;
            }
        }
        Reset();
        return false;
    }
}

// Keep these deadlines across the pull-to-rotation handoff. A late observation
// can cover the whole gap, but a picture from mid-stride cannot aim an attack.
internal struct CombatTiming
{
    public const int StopMs = 150;
    public long StepUntil { get; private set; }
    private int? _side;
    public readonly bool Moved => _side.HasValue;
    public readonly bool Strafed => _side is -1 or 1;
    public readonly bool ReachedCentre(double x) => Strafed && FarmGuard.Centred(_side.GetValueOrDefault(), x);
    private long _moveAfter;

    public void Step(long until, int side) => (StepUntil, _side) = (until, side);
    public void Released(long now) => StepUntil = now;
    public readonly bool CanAttack(long captured, long now) =>
        StepUntil == 0 || captured >= StepUntil && now >= StepUntil + StopMs;
    public readonly bool CanMove(long now) => now >= Math.Max(StepUntil, _moveAfter);

    public void Attack(long now, BattleStep step)
    {
        _side = null;
        int gap = step.Key is "E" or "Q" or "R" ? 300 : 160;
        _moveAfter = Math.Max(_moveAfter, now + step.Duration + gap);
    }
}

// Compare fractions of the slot, not red lengths at different distances.
// An explicit wait or a character switch must not look like sustained misses.
internal sealed class DamageFeedback
{
    private double? _ratio;
    private long _started, _lastAttack;
    private int _attacks;

    public void Reset() => (_ratio, _attacks) = (null, 0);

    public void Attack(long now)
    {
        if (now - _lastAttack > 1500) Reset();
        if (_attacks++ == 0) _started = now;
        _lastAttack = now;
    }

    public bool Missed(long now, int fill, int total)
    {
        if (fill <= 0 || total <= 0 || now - _lastAttack > 1500) { Reset(); return false; }
        double ratio = (double)fill / total;
        if (!_ratio.HasValue || _ratio.Value - ratio >= .015 || ratio - _ratio.Value > .15)
        {
            _ratio = ratio;
            _started = now;
            return false;
        }
        return _attacks >= 2 && now - _started >= 3200;
    }
}

internal sealed class LandingSettle
{
    private long? _since;
    public long? Since => _since;
    public void Reset() => _since = null;

    public bool Ready(long capturedMs, bool mounted)
    {
        if (mounted) { Reset(); return false; }
        _since ??= capturedMs;
        return capturedMs - _since >= 2500;
    }
}

// One pass per combat landing. A late frame never causes two switches to be sent together.
internal sealed class LandingScan(long lastSwitchAt, long arrivedAt, int partySize, bool stopped = false)
{
    public const int BrakeMs = 55;
    private long? _brakeAt = stopped ? null : arrivedAt + 80;
    private long _observeAfter = stopped ? arrivedAt : 0;
    private long _anchorAt;
    private WorldPoint _anchor;
    public bool Settled { get; private set; }
    public bool TimedOut(long now) => _brakeAt == null && !Settled && now - _observeAfter >= 2200;

    // Forecast only the release of W. Never use this projection as an arrival fix.
    public static bool Approaching(WorldPoint here, WorldPoint target, WorldPoint velocity, long ageMs, double radius)
    {
        if (ageMs is < 0 or > 300) return false;
        double speed = velocity.DistanceTo(default);
        if (speed < 3) return false;
        double seconds = Math.Min((ageMs + 150) / 1000d, 4 / speed);
        var projected = new WorldPoint(here.X + velocity.X * seconds, here.Y + velocity.Y * seconds);
        return projected.DistanceTo(target) <= radius;
    }

    public void ObserveStop(WorldPoint here, long capturedMs)
    {
        if (_brakeAt != null || Settled || capturedMs < _observeAfter || capturedMs <= _anchorAt) return;
        if (_anchorAt == 0 || capturedMs - _anchorAt > 500 || here.DistanceTo(_anchor) > .65)
            (_anchor, _anchorAt) = (here, capturedMs);
        else if (capturedMs - _anchorAt >= 180) Settled = true;
    }
    private const int IntervalMs = 1500;
    private readonly int[] _slots = partySize == 2 ? [0, 1, 0] : [0, 1, 2, 0];
    private int _index;
    private long _nextAt = lastSwitchAt + IntervalMs;
    private readonly PartyChange _change = new();
    private bool _retried;
    private int _retryFrom;

    public void Requested(long now, int active, int wanted) => _change.Request(now, active, wanted);

    public ChangeResult Observe(long captured, int active)
    {
        var result = _change.Observe(captured, active);
        if (result == ChangeResult.Missed && !_retried)
        {
            _retryFrom = active;
            _nextAt += PartyChange.RetryMs - IntervalMs;
        }
        return result;
    }

    public void Log(RunContext run, int active, ChangeResult result) => _change.Log(run, active, result);

    // Give the cruise key time to come up before tapping it to cancel auto-forward.
    public bool TakeBrake(long now)
    {
        if (_brakeAt is not { } due || now < due) return false;
        _brakeAt = null;
        _observeAfter = now + BrakeMs;
        _nextAt = Math.Max(_nextAt, now + BrakeMs + 80);
        return true;
    }

    public bool Complete(long now) => _index == _slots.Length && now >= _nextAt && _retryFrom == 0;
    public void Resume(long now)
    {
        _nextAt = now + IntervalMs;
        _retryFrom = 0;
        _change.Cancel();
        if (_index != 0) return;
        _observeAfter = now;
        _anchorAt = 0;
        Settled = false;
    }

    public int? NextSlot(long now, int active = 0)
    {
        if (_brakeAt != null || now < _nextAt) return null;
        _retried = _retryFrom > 0 && active == _retryFrom;
        _retryFrom = 0;
        if (_retried)
        {
            _nextAt = now + IntervalMs;
            return _slots[_index - 1];
        }
        if (_index == _slots.Length) return null;
        _nextAt = now + IntervalMs;
        return _slots[_index++];
    }
}

internal enum LockAction { Wait, Probe, Engage, Unlock, Leave, Scan, UnlockThenScan }

internal sealed class LockSearch
{
    public int Attempts { get; private set; }
    public bool SawStar { get; private set; }
    private long _deadline;

    private bool _opening;
    private long? _landingAt;
    public void Start(bool opening = false, long? landingAt = null)
    {
        (Attempts, SawStar, _opening, _landingAt) = (0, false, opening, landingAt);
        _deadline = landingAt + 2500 ?? 0;
    }
    public void Delay(long ms)
    {
        _deadline += ms;
        _landingAt += ms;
    }

    public bool Due(long now) => now >= _deadline;

    // Only use idle time between landing probes. Walking entry and residual
    // searches have no such window. Never move a probe to fit a switch.
    public bool CanCheckOpener(long now) =>
        _opening && _landingAt.HasValue && !SawStar && Attempts is 1 or 2 && _deadline - now >= 650;

    public LockAction Observe(long now, bool star, bool target, bool exhausted)
    {
        if (exhausted) return star ? LockAction.Unlock : LockAction.Leave;
        if (Attempts == 0 && !SawStar && _landingAt.HasValue && now < _deadline) return LockAction.Wait;
        if (star && !SawStar)
        {
            SawStar = true;
            _deadline = now + 5000;
        }
        if (SawStar)
        {
            if (target && now <= _deadline) return LockAction.Engage;
            if (now < _deadline) return LockAction.Wait;
            if (_opening) return star ? LockAction.UnlockThenScan : LockAction.Scan;
            return star ? LockAction.Unlock : LockAction.Leave;
        }
        if (Attempts > 0 && now < _deadline) return LockAction.Wait;
        if (Attempts >= (_opening && !_landingAt.HasValue ? 1 : 3))
            return _opening ? LockAction.Scan : LockAction.Leave;
        Attempts++;
        _deadline = now + 1000;
        // Anchor retries to the first unmounted frame, not to the previous input.
        if (_landingAt is { } start && Attempts < 3)
            _deadline = Math.Max(_deadline, start + (Attempts == 1 ? 5000 : 7000));
        return LockAction.Probe;
    }
}

internal static class FarmGuard
{
    public const int CloseWidth = 112;
    public const int MeleeWindowMs = 3600;
    public const int ProbeIntervalMs = 1150;
    private const int MaxApproachStrafeMs = 440;

    internal static PullSelection SelectPull(int wanted, int active, int attempts, long elapsed)
    {
        if (attempts == 0) return wanted == active ? PullSelection.Ready : PullSelection.Request;
        if (elapsed < 650) return PullSelection.Wait;
        if (wanted == active) return PullSelection.Ready;
        if (elapsed < (attempts == 1 && active > 0 ? PartyChange.RetryMs : 1200)) return PullSelection.Wait;
        return active == 0 || attempts >= 2 ? PullSelection.Unconfirmed : PullSelection.Request;
    }

    public static int CentreTurn(double columnX, double pixelsPerDegree)
    {
        int dx = Math.Clamp((int)Math.Round((columnX - 960) * .042 * pixelsPerDegree), -280, 280);
        return Math.Abs(dx) <= 14 ? 0 : dx;
    }

    // No ranged slot: walk first. Reserve the last short step for a stationary hit.
    public static MeleeOpening Melee(bool room, bool orbiting, long remainingMs, bool probeDue)
    {
        if (!room) return MeleeOpening.Leave;
        if (orbiting || remainingMs <= MaxApproachStrafeMs + CombatTiming.StopMs) return MeleeOpening.Finish;
        return probeDue ? MeleeOpening.Probe : MeleeOpening.Approach;
    }

    public static bool AboveView(double x, double y) => y < 1080 * .38 && StarRadiusSquared(x, y) > 1;
    public static bool HighTarget(double x, double y) => Math.Abs(x - 960) <= 1920 * .075 && AboveView(x, y);

    // This is the complete slot at 1080p, never the remaining length of red.
    public static bool DistantAtEdge(bool edge, int totalWidth) => edge && totalWidth is > 0 and < 82;

    // A pull owns a lock. Without it, let the existing lost-lock check run.
    // A lone coarse contour can confirm a locked hit but gives no distance.
    public static int? OpeningWidth(bool locked, bool detected, int? matchedWidth) =>
        !locked ? null : detected ? matchedWidth : 0;

    // An unlocked, lingering sliver must not immediately re-enter combat.
    // After the interval a new lock can probe again from the new position.
    public static bool IgnoreReleasedBar(bool locked, int? matched, int? visible, bool cooling) =>
        locked ? cooling && (matched == null || DistantAtEdge(true, matched.Value))
            : DistantAtEdge(true, visible.GetValueOrDefault());

    public static bool CanFollowLock(int misses, long? lowAt, long lastBar, bool wide) =>
        misses >= 3 && !wide && lowAt >= lastBar - 140;

    public static bool ShinyStep(Target? target, bool combo) =>
        target is { FixedBar: false, RequiresLock: false } bar && (combo || bar.CenterY < 400 && bar.TotalWidth < CloseWidth);

    // Native S and mixed S make the same decision at one search position.
    // The caller counts this attempt before asking whether another is useful.
    public static FollowUp AfterFight(FightExit exit, int clears, int misses) => exit switch
    {
        FightExit.TimedOut or FightExit.Leashed => FollowUp.Leave,
        FightExit.Cleared => FollowUp.Residual,
        _ when clears > 0 => FollowUp.Residual,
        FightExit.NoTarget when misses >= 2 => FollowUp.Leave,
        _ => FollowUp.Retry
    };

    public static int SlotWidth(int fill, int height) =>
        Math.Max(fill, (int)Math.Round(height * (height >= 8 ? 23.6 : 25.0)) - (height >= 8 ? 8 : 2));

    public static double StarRadiusSquared(double x, double y) =>
        (x - 960) * (x - 960) / (660d * 660) + (y - 555) * (y - 555) / (395d * 395);

    // A low fill on a locked, central enemy is only a candidate. Disappearing
    // at the edge of the view or while still healthy must not suppress a later visit.
    public static bool LowFill(int fill, int total) => fill > 0 && fill <= total / 4;
    public static bool LowMob(double starX, double starY, int fill, int total) =>
        LowFill(fill, total) && StarRadiusSquared(starX, starY) <= 1;

    // After a normal disappearance use the small v92 cursor offsets. A lost
    // target requires a wider fan, in degrees relative to the previous view.
    public static int ProbeOffset(bool lost, int attempt, double pixelsPerDegree)
    {
        if (!lost) return attempt switch { 1 => 140, 2 => -280, _ => 0 };
        int degrees = attempt switch { 0 => 60, 1 => -120, 2 => 180, _ => 0 };
        return (int)Math.Round(degrees * pixelsPerDegree);
    }

    // Stop inside the same dead band used to start a strafe, or on crossing it.
    public static bool Centred(int side, double x) => side * (x - 960) < 95;

    // One lateral correction, then give the attack priority. Prefer the whole
    // matching slot's centre over the visible part of the red fill.
    public static int Strafe(double starX, double starY, Target? matched, bool approaching)
    {
        if (AboveView(starX, starY) || matched is { RequiresLock: true }) return 0;
        double x = matched?.CenterX ?? starX;
        double dx = x - 960;
        double ratio = Math.Abs(dx) / 960;
        double tolerance = approaching ? .17 : .26;
        if (Centred(Math.Sign(dx), x) || ratio <= tolerance && StarRadiusSquared(x, starY) <= .45 * .45)
            return 0;
        double ms = approaching ? Math.Clamp(220 + 480 * ratio, 260, MaxApproachStrafeMs) : Math.Clamp(100 + 580 * ratio, 140, 480);
        return Math.Sign(dx) * (int)Math.Round(ms);
    }

    public static int PullStepMs(int shots, bool moved, bool edge, bool high, bool circling) =>
        moved || edge || high || circling || shots is < 1 or >= 4 ? 0 : shots == 2 ? 480 : 440;

    // A distant bar can already be visible at lock-on. Give the opening shot
    // its observation window. A new bar during the next step ends the pull.
    public static bool PullComplete(int? width, bool ranged, int shots, long captured, long observeAfter,
        double? before, Target? matched)
    {
        if (!width.HasValue) return false;
        if (!ranged) return true;
        if (shots == 0 || captured < observeAfter) return false;
        // A pre-existing distant bar is not proof the first projectile reached it.
        // After one retry let the rotation evaluate longer-term damage feedback.
        return before == null || width >= CloseWidth || shots >= 2 || matched is { RequiresLock: true } ||
            matched is { TotalWidth: > 0 } bar && before.Value - (double)bar.Width / bar.TotalWidth >= .015;
    }

    public static bool LaunchFix(long now, long captured, long started) =>
        captured >= started && now - captured is >= 0 and <= 500;

    // A lingering combo is evidence of combat, not proof the target is still in view.
    public static TargetState Target(bool bar, bool fighting, int misses, long absentMs)
    {
        if (bar) return TargetState.Visible;
        if (misses < 3 || absentMs < (fighting ? 1200 : 1600)) return TargetState.Wait;
        return fighting ? TargetState.Rescan : TargetState.Clear;
    }

    public static bool Cast(bool? ready, long elapsed, int fallbackMs) =>
        ready == true ? elapsed >= 1200 : ready == null && elapsed >= fallbackMs;

    // Keep the original first bias; try the other side if that escape didn't work.
    public static bool Left(int index, int attempt, int firstSideAttempt) =>
        (index + attempt - firstSideAttempt) % 2 == 0;

    public static bool Nudge(int misses, long elapsed, bool inMap, bool fighting, bool advancing, long fixAgeMs) =>
        misses == 8 && elapsed < 1800 && !inMap && !fighting && advancing && fixAgeMs is >= 0 and < 1800;
}

/// <summary>Time a continuous loss of combat observations, never a key press.</summary>
internal sealed class CombatGap
{
    private long? _start;
    private long _spent;
    public long MissingMs(long now) => _spent + Math.Max(0, now - (_start ?? now));
    public void Restart() => (_start, _spent) = (null, 0);
    public bool Active => _start.HasValue;
    public bool Expired(long now)
    {
        _start ??= now;
        return now - _start >= 6000 || MissingMs(now) >= 20000;
    }

    public long Reset(long now)
    {
        long elapsed = Math.Max(0, now - (_start ?? now));
        _spent += elapsed;
        _start = null;
        return elapsed;
    }
}

public sealed record FarmSettings(
    double SteeringKp = 0.65, double SteeringKd = 0.12, double MaxTurnDegPerTick = 36, double SteeringDeadbandDeg = 3,
    double ForwardGateDeg = 58, bool AlwaysSprint = true,
    double MaxLeashM = 28, double SingleTargetTimeoutS = 24, double SpotTotalTimeoutS = 52, int MaxTargetsPerSpot = 5,
    double FlightScanSwitchIntervalS = 1.5,
    double FlightScanStopDistanceM = 100,
    double FlightDashCooldownS = 4.5, double WaypointTimeoutS = 25, double EngagementLimitS = 75,
    double ReviewAfterS = 95)
{
    internal const int UnlockTimeoutMs = 24000;
}

public sealed record SteeringCommand(int MouseDx, double BearingDeg, double YawErrorDeg, bool Forward);

/// <summary>PD camera steering: a turn is only sent outside the deadband; forward needs the target inside the gate.</summary>
public sealed class FarmSteering(FarmSettings settings)
{
    private long? _lastFlightTurn;

    // Flight responds with a delay. Let one correction settle before issuing another.
    public SteeringCommand Fly(WorldPoint position, WorldPoint target, double yaw, double? camera,
        long now, double pixelsPerDegree)
    {
        double bearing = Geometry.Bearing(position, target);
        double error = Geometry.Turn(yaw, bearing);
        double correction = error;
        if (camera is { } raw)
        {
            double remaining = Geometry.Turn(raw, bearing);
            if (Math.Sign(remaining) != Math.Sign(error)) correction = Math.Abs(remaining - error) > 180 ? remaining : 0;
            else if (Math.Abs(remaining) < Math.Abs(error)) correction = remaining;
        }
        int dx = 0;
        if (Math.Abs(correction) >= settings.SteeringDeadbandDeg + 1 &&
            (_lastFlightTurn is not { } last || now - last >= 200))
        {
            dx = (int)Math.Round(Math.Clamp(0.45 * correction, -24, 24) * pixelsPerDegree);
            if (dx != 0) _lastFlightTurn = now;
        }
        return new(dx, bearing, error, Math.Abs(error) <= settings.ForwardGateDeg);
    }

    private double _previousErrorDeg;
    private bool _hasPrevious;

    public void Reset()
    {
        _lastFlightTurn = null;
        _previousErrorDeg = 0;
        _hasPrevious = false;
    }

    public SteeringCommand Compute(WorldPoint position, WorldPoint target, double yawDeg, double dtS,
        double pixelsPerDegree)
    {
        double bearing = Geometry.Bearing(position, target);
        double error = Geometry.Turn(yawDeg, bearing);
        if (Math.Abs(error) < settings.SteeringDeadbandDeg)
        {
            _previousErrorDeg = error;
            _hasPrevious = true;
            return new(0, bearing, error, true);
        }
        double rate = 0;
        if (_hasPrevious && dtS > 0.005) rate = Geometry.Turn(_previousErrorDeg, error) / dtS;
        _previousErrorDeg = error;
        _hasPrevious = true;
        double degrees = Math.Clamp(settings.SteeringKp * error + settings.SteeringKd * rate,
            -settings.MaxTurnDegPerTick, settings.MaxTurnDegPerTick);
        return new((int)Math.Round(degrees * pixelsPerDegree), bearing, error,
            Math.Abs(error) <= settings.ForwardGateDeg);
    }
}

/// <summary>Sine/cosine running average, alpha 0.45. It keeps a bearing across the 0/360 wrap.</summary>
public sealed class AngleSmoother(double alpha = 0.45)
{
    private double _sin, _cos;
    private bool _started;

    public double Update(double angleDeg)
    {
        double rad = angleDeg * Math.PI / 180;
        if (!_started)
        {
            (_sin, _cos, _started) = (Math.Sin(rad), Math.Cos(rad), true);
        }
        else
        {
            _sin = alpha * Math.Sin(rad) + (1 - alpha) * _sin;
            _cos = alpha * Math.Cos(rad) + (1 - alpha) * _cos;
        }
        return (Math.Atan2(_sin, _cos) * 180 / Math.PI + 360) % 360;
    }

    public void Reset() => _started = false;
}

/// <summary>Waypoint bookkeeping of the farm line. None of it reads the screen.</summary>
public static class FarmPath
{
    /// <summary>The combat point the current flight is heading for, or the last point when none is left.</summary>
    public static int ChainEnd(Route route, int index)
    {
        int end = index;
        while (end + 1 < route.Points.Length && !route.CombatStop(route.Points[end])) end++;
        return end;
    }

    /// <summary>
    /// Where the craft is now, given where a slightly older picture saw it and how it has been moving.
    /// The decision loop acts on a captured frame, so its position trails the craft by the capture and
    /// processing delay; acting on the trailed position curves the flight and overshoots the points.
    /// The game also sustains forward motion on its own once the key has been held, which widens the
    /// gap between what was commanded and where the craft is. Leading the position by the measured
    /// velocity closes both. Never leads further than <paramref name="maxSpeed"/> allows.
    /// </summary>
    public static WorldPoint Lead(WorldPoint measured, double velocityX, double velocityY, double ageMs, double maxSpeed)
    {
        if (!double.IsFinite(ageMs) || ageMs <= 0) return measured;
        double speed = double.Hypot(velocityX, velocityY);
        if (!double.IsFinite(speed) || speed <= 0.5) return measured;
        double seconds = Math.Min(ageMs, 600) / 1000.0;
        double scale = Math.Min(speed, maxSpeed) / speed * seconds;
        return new(measured.X + velocityX * scale, measured.Y + velocityY * scale);
    }

    public static double EffectiveTimeout(double baseS, double distanceM) =>
        Math.Max(baseS, Math.Clamp(16 + Math.Max(0, distanceM) / 6.5, 25, 65));

    /// <summary>Far from the flight target the party slot alternates to trigger the mount radar; near it returns to slot one.</summary>
    public static int? FlightScanSlot(bool slotTwo, double distanceM, double stopDistanceM)
    {
        if (distanceM <= Math.Max(0, stopDistanceM)) return slotTwo ? 1 : null;
        return slotTwo ? 1 : 2;
    }

    /// <summary>
    /// The camera bearing to steer by. In flight a measured motion bearing outweighs the camera when both
    /// are available; a camera jump without a matching turn is ignored for up to three frames.
    /// </summary>
    public static double? FuseYaw(double? cameraDeg, double? trustedDeg, WorldPoint? previous, WorldPoint current,
        bool movingForward, bool airborne, int lastAppliedDx, int glitchStreak, out bool glitch)
    {
        glitch = false;
        double? motion = null;
        if (movingForward && previous is { } from && from.DistanceTo(current) >= 1.1) motion = Geometry.Bearing(from, current);
        if (airborne && motion is { } flown)
        {
            if (cameraDeg is not { } camera) return flown;
            glitch = Math.Abs(Geometry.Turn(flown, camera)) > 52;
            if (glitch) return flown;
            double m = flown * Math.PI / 180, c = camera * Math.PI / 180;
            return (Math.Atan2(0.7 * Math.Sin(m) + 0.3 * Math.Sin(c), 0.7 * Math.Cos(m) + 0.3 * Math.Cos(c)) * 180 / Math.PI + 360) % 360;
        }
        if (cameraDeg is { } raw && trustedDeg is { } trusted && glitchStreak < 3 &&
            Math.Abs(Geometry.Turn(trusted, raw)) > 65 && Math.Abs(lastAppliedDx) < 120)
        {
            glitch = true;
            return trusted;
        }
        return cameraDeg ?? trustedDeg;
    }
}
