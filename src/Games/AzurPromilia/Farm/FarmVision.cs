using Apap.Core;
using Apap.Games.AzurPromilia.Vision;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Farm;

/// <summary>
/// Prepares each frame for the farm detectors and keeps the special kibo confirmation. Every
/// detector works on the same 1920 x 1080 copy, so all of them share one coordinate system.
/// </summary>
internal sealed class FarmVision : IDisposable
{
    private readonly FarmTemplates _templates;
    private readonly SpecialKibo _special;
    private readonly SpecialConfirmation _specialVotes = new();
    private Mat? _frame;
    private (long Capture, long Sequence) _prepared;
    private Point? _star;
    private bool _readStar, _checkedTemplate;
    private Target[]? _bars;
    private readonly List<Target> _tracks = [];
    private readonly LastSliver _sliver = new();
    private long _breakAfter;
    private readonly Mat _bgr = new(), _scaled = new();

    public FarmVision(string locale)
    {
        _templates = new(locale);
        _special = new(_templates.Special);
    }

    public FarmTemplates Templates => _templates;
    public bool NameplatesAvailable => _templates.Nameplates.Length > 0;
    public Point? Star
    {
        get
        {
            if (_frame == null) return null;
            if (!_readStar) _star = LockStar.Find(_frame);
            _readStar = true;
            return _star;
        }
    }
    public bool Locked => Star != null;
    private CombatRing? _ring;
    private readonly GroundStrip _strip = new();
    internal GroundStrip Strip => _strip;
    internal Rect RingHit => _ring?.Hit ?? default;
    public void ResetRing()
    {
        _ring?.Reset();
        _strip.Reset();
    }
    public RingColor ReadRing(Frame frame, RingAction enabled)
    {
        if (!Prepare(frame) || _frame == null) return RingColor.None;
        if ((enabled & (RingAction.Gold | RingAction.Red)) != 0)
        {
            var ring = (_ring ??= new()).Observe(_frame, Star, frame.CapturedMs, enabled);
            if (ring != RingColor.None) return ring;
        }
        return (enabled & RingAction.Strip) != 0 && _strip.Observe(_frame, frame.CapturedMs)
            ? RingColor.Strip : RingColor.None;
    }
    public bool Combo => _frame != null && ComboLabel.Visible(_frame, _templates);
    public void ForgetSliver() => _sliver.Reset();
    private Target[] Bars(Mat image) => _bars ??= EnemyBars.Detect(image, _sliver.Pending(_capturedMs) ? _tracks : null);
    private long _capturedMs;

    public bool CanChase(Frame frame, GameVision vision, bool combo)
    {
        if (!Prepare(frame) || _frame == null) return false;
        // A full-resolution fallback is useful only if some bar could trigger a step.
        foreach (var bar in Bars(_frame))
            if (FarmGuard.ShinyStep(bar, combo))
                return FarmGuard.ShinyStep(Enemy(matchStar: ConfirmLock(frame, vision)), combo);
        return false;
    }

    // Only pay for the native lock check when there is a low moving bar to match.
    public bool LowLockedMob(Frame frame, GameVision vision)
    {
        ForgetSliver();
        if (!Prepare(frame) || _frame == null) return false;
        foreach (var candidate in Bars(_frame))
        {
            if (candidate.FixedBar || !FarmGuard.LowFill(candidate.Width, candidate.TotalWidth)) continue;
            if (!ConfirmLock(frame, vision) || Star is not { } star ||
                Enemy(matchStar: true) is not { FixedBar: false } bar) return false;
            _sliver.Remember(frame.CapturedMs, bar, star.X, star.Y);
            return FarmGuard.LowMob(star.X, star.Y, bar.Width, bar.TotalWidth);
        }
        return false;
    }

    public bool FinishSliver(Frame frame, GameVision vision)
    {
        if (!_sliver.Pending(frame.CapturedMs) || !Prepare(frame) || _frame == null) return false;
        if (Bars(_frame).Length != 0 || _tracks.Count == 0 || !ConfirmLock(frame, vision) || Star is not { } star)
        {
            ForgetSliver();
            return false;
        }
        return _sliver.TryHit(frame.CapturedMs, star.X, star.Y, _tracks);
    }

    // Before toggling a lock or moving, cross-check a missing fast marker at native resolution.
    public bool ConfirmLock(Frame frame, GameVision vision)
    {
        if (!Prepare(frame)) return false;
        if (!Locked && !_checkedTemplate)
        {
            _star = vision.Star1080(frame);
            _checkedTemplate = true;
        }
        return Locked;
    }

    public Target? VisibleEnemy(Frame frame, GameVision vision, BossReading? boss = null)
    {
        if (!Prepare(frame) || _frame == null) return null;
        var bars = Bars(_frame);
        if (bars.Length != 0 || boss != null) ForgetSliver();
        if (boss == null && Array.Exists(bars, b => b.RequiresLock))
            ConfirmLock(frame, vision);
        return Enemy(boss: boss);
    }

    public Target? Enemy(bool matchStar = false, BossReading? boss = null)
    {
        if (_frame == null) return null;
        var bars = Bars(_frame);
        if (bars.Length == 0) return null;
        if (boss is { Ratio: > 0 } hp)
        {
            // Do not let a short HUD strip steer the camera or trigger a chase.
            // A separate floating bar still rules out a clean boss observation.
            foreach (var bar in bars)
                if (!bar.RequiresLock && !bar.FixedBar && !hp.MatchesFill(bar.CenterX - bar.TotalWidth * .5, bar.CenterY, bar.Width))
                    return bar;
            foreach (var bar in bars)
                if (!bar.RequiresLock) return bar with { FixedBar = true, CenterX = (BossReading.Left + BossReading.Right) * .5 };
            return null;
        }
        if (matchStar) return Star is { } star ? Target.LockedBar(bars, star.X, star.Y) : null;
        foreach (var bar in bars)
            if (!bar.RequiresLock || Star is { } marker && bar.MatchesSlot(marker.X, marker.Y)) return bar;
        return null;
    }

    public bool BreakVisible(Frame frame, long now)
    {
        if (now < _breakAfter || !Prepare(frame) || _frame == null) return false;
        _breakAfter = now + 150;
        return BreakPrompt.Visible(_frame, _templates);
    }

    /// <summary>The last prepared frame as 1920 x 1080 BGR. It is replaced by the next Prepare.</summary>
    public Mat? Frame1080 => _frame;

    /// <summary>Stretches the client area to 1920 x 1080. False when the frame has no usable picture.</summary>
    public bool Prepare(Frame frame)
    {
        if (_frame != null && _prepared == (frame.CaptureId, frame.Sequence)) return true;
        _prepared = (frame.CaptureId, frame.Sequence);
        _capturedMs = frame.CapturedMs;
        _readStar = _checkedTemplate = false;
        _bars = null;
        _tracks.Clear();
        _frame = null;
        if (frame.Content.Width < 2 || frame.Content.Height < 2) return false;
        using var view = frame.View();
        using var area = view.Crop(frame.Content);
        Cv2.CvtColor(area, _bgr, ColorConversionCodes.BGRA2BGR);
        if (frame.Content is { Width: 1920, Height: 1080 }) _frame = _bgr;
        else
        {
            Cv2.Resize(_bgr, _scaled, new Size(1920, 1080), 0, 0, InterpolationFlags.Linear);
            _frame = _scaled;
        }
        return true;
    }

    // Only an independent world marker or a second, aligned minimap
    // detector can corroborate a pin. Never feed two votes from one frame.
    public SpecialHit Watch(IconHit? candidate, long capturedMs, FarmPreset? options = null)
    {
        if (_frame == null) return SpecialHit.Miss;
        bool dual = candidate is { InWorld: true };
        var alternate = dual || options?.RequireWorld == true && candidate != null ? SpecialHit.Miss : _special.DetectOnMinimap(_frame);
        var pin = candidate is { } icon ? new SpecialHit(true, "farmShiny.hit.minimap", icon.Score, icon.Dx, icon.Dy) : alternate;
        // A shared miss can be due to the map scale. Require the labelled
        // world marker in the fallback. A floating icon alone has no map fix.
        if (candidate == null && alternate.Detected) dual = _special.DetectScreen(_frame).Detected;
        bool aligned = candidate != null && alternate.Detected &&
            double.Hypot(pin.OffsetX - alternate.OffsetX, pin.OffsetY - alternate.OffsetY) <= 6;
        return _specialVotes.Observe(capturedMs, pin.OffsetX, pin.OffsetY, dual, aligned, options, pin.Confidence) switch
        {
            SpecialProof.World => pin with { Evidence = "mini+world" },
            SpecialProof.Templates => pin with { Evidence = "mini+template" },
            _ => SpecialHit.Miss
        };
    }

    // A stale minimap invalidates votes, but combat still needs the prepared world picture.
    public void ResetVotes() => _specialVotes.Reset();

    /// <summary>A menu, a popup or a lost picture interrupts the frame sequence: start the window over.</summary>
    public void ResetConfirm()
    {
        ResetRing();
        ForgetSliver();
        ResetVotes();
        _frame = null;
        _readStar = false;
        _bars = null;
    }

    public void Dispose()
    {
        _strip.Dispose();
        _ring?.Dispose();
        _bgr.Dispose();
        _scaled.Dispose();
        _templates.Dispose();
    }
}
