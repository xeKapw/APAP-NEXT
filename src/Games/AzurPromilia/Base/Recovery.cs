using Apap.Core;

namespace Apap.Games.AzurPromilia.Base;

public enum RecoveryMoveKind { Back, Forward, ForwardJump, ForwardStrafe, Strafe, Climb }

/// <summary>A climb with a dash presses sprint 130 ms into the hold. A strafe goes right unless it is left.</summary>
public sealed record RecoveryMove(RecoveryMoveKind Kind, double Seconds, bool Left = false, bool Dash = false);

/// <summary>One rung of the recovery ladder: timed moves between a leading and a trailing pause.</summary>
public sealed record RecoveryRoutine(bool StopFirst, RecoveryMove[] Moves, double LeadSeconds = 0, double TailSeconds = 0);

public static class RecoveryLadder
{
    public const double JumpTapS = 0.055, JumpGapS = 0.18, GroundBackS = 0.4, StrafeTailS = 0.36;
    public const double FlightLeadS = 0.05, FlightTailS = 0.06, FlightSideS = 0.65, FlightSideClimbS = 1.2;
    public const double TurnStallS = 0.55, MountRetryBackS = 0.45;
    public const int FlightSkipAfter = 4;

    /// <summary>A ground blockage: a running double jump first, then back off and jump forward to the side.</summary>
    public static RecoveryRoutine Ground(StuckSeverity severity, bool preferLeft = false) => severity == StuckSeverity.Mild
        ? new(false, [new(RecoveryMoveKind.ForwardJump, StrafeTailS)])
        : new(true, [new(RecoveryMoveKind.Back, GroundBackS), new(RecoveryMoveKind.ForwardStrafe, StrafeTailS, Left: preferLeft)]);

    /// <summary>Turning in place without moving: a short forward pulse restores the view.</summary>
    public static RecoveryRoutine TurnStall() => new(true, [new(RecoveryMoveKind.Forward, TurnStallS)]);

    /// <summary>Back off and strafe. Repeated mixed-flight stalls need room to clear the same obstacle.</summary>
    public static RecoveryRoutine Side(bool left, int attempt = 1) =>
        new(false, [new(RecoveryMoveKind.Back, .45),
            new(RecoveryMoveKind.Strafe, FlightSideS * Math.Clamp(attempt, 1, 2), Left: left)],
            FlightLeadS, FlightTailS);

    public static RecoveryRoutine Flight(int attempt, bool preferLeft)
    {
        double back = attempt <= 1 ? 0.45 : 0.55;
        if (attempt <= 2)
            return new(false, [new(RecoveryMoveKind.Back, back),
                new(RecoveryMoveKind.Climb, attempt <= 1 ? 1.3 : 2.0, Dash: true)], FlightLeadS, FlightTailS);
        return new(false, [new(RecoveryMoveKind.Back, back),
            new(RecoveryMoveKind.Strafe, FlightSideS, Left: preferLeft),
            new(RecoveryMoveKind.Climb, FlightSideClimbS)], FlightLeadS, FlightTailS);
    }

    public static bool SkipsWaypoint(bool airborne, StuckSeverity severity, int consecutiveRecoveries) =>
        airborne ? consecutiveRecoveries >= FlightSkipAfter : severity == StuckSeverity.Severe;
}

/// <summary>Resolves the name of a bound key to an input action.</summary>
public readonly record struct KeyActions(Func<string, int, InputAction> Hold, Func<string, int, InputAction> Tap,
    Func<string, InputAction> Drop);

/// <summary>Timed inputs played one after another. Each entry sends one action, or only waits,
/// and then holds the sequence until its time is up, so nothing sleeps on the task thread.</summary>
public sealed class ActionScript
{
    private readonly Queue<(InputAction? Action, int WaitMs)> _steps = new();
    private long _resumeAt;
    private bool _waiting;

    public bool Busy => _waiting || _steps.Count > 0;

    public void Add(InputAction? action, int waitMs) => _steps.Enqueue((action, waitMs));

    public void Wait(int waitMs) => Add(null, waitMs);

    public void Clear()
    {
        _steps.Clear();
        _waiting = false;
    }

    /// <summary>Sends the next action once its turn comes. True while the sequence is not finished.</summary>
    public bool Tick(long nowMs, RunContext run)
    {
        if (_waiting)
        {
            if (nowMs < _resumeAt) return true;
            _waiting = false;
        }
        if (_steps.Count == 0) return false;
        var (action, wait) = _steps.Dequeue();
        if (action is { } step) run.Send(step);
        (_resumeAt, _waiting) = (nowMs + wait, true);
        return true;
    }

    /// <summary>
    /// Queues one rung of the ladder. The caller stops or keeps forward first, as StopFirst says.
    /// A caller that steers with timed forward holds passes <paramref name="holdForward"/> and gets a
    /// forward hold for the length of each jumping move.
    /// </summary>
    public void Play(RecoveryRoutine routine, KeyActions keys, bool holdForward = false)
    {
        Wait((int)Math.Round(routine.LeadSeconds * 1000));
        foreach (var move in routine.Moves)
        {
            int ms = (int)Math.Round(move.Seconds * 1000);
            int jump = (int)Math.Round(RecoveryLadder.JumpTapS * 1000);
            switch (move.Kind)
            {
                case RecoveryMoveKind.Back:
                    Add(keys.Hold("backward", ms), ms);
                    break;
                case RecoveryMoveKind.Forward:
                    Add(keys.Hold("forward", ms), ms);
                    break;
                case RecoveryMoveKind.Strafe:
                    Add(keys.Hold(move.Left ? "left" : "right", ms), ms);
                    break;
                case RecoveryMoveKind.Climb:
                    if (!move.Dash || ms < 650)
                    {
                        Add(keys.Hold("jump", ms), ms);
                        break;
                    }
                    Add(keys.Hold("jump", ms), 130);
                    Add(keys.Tap("sprint", 75), ms - 130);
                    break;
                default:
                    // A double jump while moving: forwards, or forwards and to one side.
                    string side = move.Left ? "left" : "right";
                    bool strafe = move.Kind == RecoveryMoveKind.ForwardStrafe;
                    if (strafe) Add(keys.Hold(side, jump + 180 + jump + ms), 0);
                    if (holdForward) Add(keys.Hold("forward", jump + 180 + jump + ms), 0);
                    Add(keys.Tap("jump", jump), (int)Math.Round(RecoveryLadder.JumpGapS * 1000));
                    Add(keys.Tap("jump", jump), ms);
                    if (strafe) Add(keys.Drop(side), 0);
                    break;
            }
        }
        Wait((int)Math.Round(routine.TailSeconds * 1000));
    }
}
