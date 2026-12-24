using Apap.Core;

namespace Apap.Games.AzurPromilia.Farm;

// Shared by both combat loops. Count eligible samples only. HUD resets clear
// the detector's arc history, but keep the totals for this fight.
internal sealed class RingDiagnostics
{
    // Only immutable coordinates and timing cross to the overlay. Never retain a frame.
    internal sealed record Cue(long Window, long Capture, long At, OpenCvSharp.Rect Area,
        RingColor Color, string Status, string Keys, long Elapsed);
    internal static volatile Cue? Latest;
    internal static volatile Cue? Pending;
    private OpenCvSharp.Rect _area;
    private long _first;
    private RingAction _action;
    private long _nextReport, _frame;
    private int _samples, _locked, _red, _gold, _strip, _cross, _sent, _skipped;

    internal void Begin(RingAction action, long now)
    {
        _action = action;
        _nextReport = now + 15000;
        _frame = -1;
        _samples = _locked = _red = _gold = _strip = _cross = _sent = _skipped = 0;
    }

    internal RingColor Read(FarmVision vision, Frame frame, RunContext run)
    {
        if (run.NowMs >= _nextReport) Report(run);
        var color = vision.ReadRing(frame, _action);
        if (frame.Sequence != _frame)
        {
            _frame = frame.Sequence;
            _samples++;
            if ((_action & (RingAction.Red | RingAction.Gold)) != 0 && vision.Locked) _locked++;
        }
        if (color == RingColor.Red) _red++;
        if (color == RingColor.Gold) _gold++;
        if (color == RingColor.Strip)
        {
            _strip++;
            if (vision.Strip.Crossing) _cross++;
        }
        if (color != RingColor.None)
        {
            _area = color == RingColor.Strip ? GroundStrip.Region : vision.RingHit;
            _first = color == RingColor.Strip ? vision.Strip.First : frame.CapturedMs;
            Pending = null;
        }
        else if ((_action & RingAction.Strip) != 0 && vision.Strip.Pending)
            Pending = new(frame.WindowId, frame.CaptureId, frame.CapturedMs, GroundStrip.Region,
                RingColor.Strip, "boxes.stripPending", "", frame.CapturedMs - vision.Strip.First);
        else Pending = null;
        return color;
    }

    internal void Sent(RunContext run, Frame frame, RingColor color, long age, string keys, string reason)
    {
        _sent++;
        long elapsed = run.NowMs - _first;
        Latest = new(frame.WindowId, frame.CaptureId, frame.CapturedMs, _area, color,
            reason.Length == 0 ? "boxes.defenseSent" : "boxes.dodge." + reason, keys, elapsed);
        run.Log.Add(color == RingColor.Gold ? "farm.guard" : "farm.dodge",
            $"ring={color} frame={frame.Sequence} age={age}ms sent={_sent} keys={keys} total={elapsed}ms" + (reason.Length == 0 ? "" : $" noSide={reason}"));
    }

    internal void Skip(RunContext run, Frame frame, RingColor color, string reason)
    {
        _skipped++;
        Latest = new(frame.WindowId, frame.CaptureId, frame.CapturedMs, _area, color,
            "boxes.skip." + reason, "", run.NowMs - _first);
        run.Log.Add("farm.ringSkipped",
            $"ring={color} frame={frame.Sequence} age={run.NowMs - frame.CapturedMs}ms reason={reason} total={run.NowMs - _first}ms");
    }

    internal void Report(RunContext run)
    {
        if (_action == RingAction.Off) return;
        _nextReport = run.NowMs + 15000;
        run.Log.Add("farm.ringStats",
            $"mode={_action} samples={_samples} locked={_locked} red={_red} gold={_gold} strip={_strip} crossing={_cross} sent={_sent} skipped={_skipped}");
    }
}
