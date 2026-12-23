using Apap.Core;

namespace Apap.Games.AzurPromilia.Base;

public enum StuckSeverity { None, Mild, Moderate, Severe }

// A locked camera can keep W moving at full speed in the wrong direction.
// Compare with the aim in effect BEFORE this displacement, including at a bend.
internal sealed class ForwardDrift
{
    private readonly ConfirmTracker _wrong = new(2, 2);
    private WorldPoint? _aim;
    private bool _retried;

    public void Reset(bool newLeg)
    {
        _aim = null;
        _wrong.Reset();
        if (newLeg) _retried = false;
    }

    public void Aim(WorldPoint point) => _aim = point;

    public StuckSeverity Measure(WorldPoint from, WorldPoint here)
    {
        if (_aim is not { } aim) return StuckSeverity.None;
        double length = from.DistanceTo(here), reach = from.DistanceTo(aim);
        if (length is < 1.4 or > 9 || reach < 1.4)
        {
            _wrong.Reset();
            return StuckSeverity.None;
        }
        double along = ((here.X - from.X) * (aim.X - from.X) + (here.Y - from.Y) * (aim.Y - from.Y)) / reach;
        if (along >= .7 * length) _retried = false;
        if (!_wrong.Push(along < .2 * length)) return StuckSeverity.None;
        _wrong.Reset();
        if (_retried) return StuckSeverity.Moderate;
        _retried = true;
        return StuckSeverity.Mild;
    }
}

/// <summary>
/// Raises a severity when the measured position stays within the progress distance for a whole window,
/// 3.2 s while commanding a move or 3.0 s while only turning. Real progress towards the target clears the
/// streak. A turn window of zero leaves turning in place to the caller. A caller that moves in short
/// pulses reports each pause with <see cref="Pause"/>; the paused time does not count towards the window.
/// </summary>
public sealed class StuckDetector(double checkWindowS = 3.2, double spinStallWindowS = 3.0, double minProgressM = 1.8)
{
    private WorldPoint? _anchor;
    private double _anchorAtS;
    private int _recoveries;
    private bool _wasMoving;
    private double? _referenceDistanceM;
    private double _pausedS;
    private double? _pauseStartedS;

    public int ConsecutiveRecoveries => _recoveries;

    public void Reset()
    {
        _anchor = null;
        _recoveries = 0;
        _wasMoving = false;
        _referenceDistanceM = null;
        _pausedS = 0;
        _pauseStartedS = null;
    }

    public void RecoveryCompleted()
    {
        _anchor = null;
        _wasMoving = false;
        _pausedS = 0;
        _pauseStartedS = null;
    }

    /// <summary>Records that the caller stopped commanding a move. The window stands still until the next update.</summary>
    public void Pause(double nowS) => _pauseStartedS ??= nowS;

    public StuckSeverity Update(WorldPoint position, bool commandingMove, double nowS, double? distanceToTargetM)
    {
        if (_anchor is not { } anchor || commandingMove && !_wasMoving)
        {
            (_anchor, _anchorAtS, _wasMoving) = (position, nowS, commandingMove);
            return StuckSeverity.None;
        }
        _wasMoving = commandingMove;
        if (_pauseStartedS is { } paused)
        {
            _pausedS += Math.Max(0, nowS - paused);
            _pauseStartedS = null;
        }
        if (anchor.DistanceTo(position) >= minProgressM)
        {
            _anchor = position;
            _anchorAtS = nowS;
            _pausedS = 0;
            // Progress only clears the streak when the target itself is closer than at the last blockage.
            bool advanced = _referenceDistanceM is not { } reference || distanceToTargetM is not { } current ||
                current <= reference - minProgressM;
            if (advanced)
            {
                _recoveries = 0;
                _referenceDistanceM = null;
            }
            return StuckSeverity.None;
        }
        if (!commandingMove && spinStallWindowS <= 0) return StuckSeverity.None;
        if (nowS - _anchorAtS - _pausedS < (commandingMove ? checkWindowS : spinStallWindowS)) return StuckSeverity.None;
        _anchor = position;
        _anchorAtS = nowS;
        _pausedS = 0;
        _recoveries++;
        if (distanceToTargetM is { } distance)
            _referenceDistanceM = _referenceDistanceM is { } prior ? Math.Min(prior, distance) : distance;
        return _recoveries switch { 1 => StuckSeverity.Mild, 2 => StuckSeverity.Moderate, _ => StuckSeverity.Severe };
    }
}
