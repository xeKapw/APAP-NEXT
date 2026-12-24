using Apap.Core;
using Apap.Games.AzurPromilia.Farm;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Vision;

public enum BoxStyle { Region, Hit, Locked, Warning, Discovery }
public readonly record struct DetectionBox(PixelRect Area, string Label, BoxStyle Style, string Detail = "", bool Circle = false);

// Independent single-frame probes plus read-only defense events from the running job.
public sealed class CombatOverlayReader : IDisposable
{
    private readonly ScreenRules _rules;
    private readonly ReadText _text;
    private readonly FarmVision _farm;
    private readonly DiscoveryVision? _discovery;
    private readonly List<DetectionBox> _boxes = [];
    private PixelRect _content;

    public CombatOverlayReader(string visualRoot, string locale, string? models, ReadText text)
    {
        _rules = ScreenRules.Load(visualRoot, locale);
        _text = text;
        _farm = new(locale);
        _discovery = DiscoveryVision.Open(models);
        if (_discovery != null) _discovery.WorldBoxes = [];
    }

    // Combat uses stretched 1920x1080, world icons keep aspect, minimap uses its own crop.
    private PixelRect Box(double x, double y, double w, double h) =>
        new Area("stretch", x, y, w, h).Bounds(_content);
    private PixelRect Box(Rect r) => Box(r.X, r.Y, r.Width, r.Height);

    private void Add(PixelRect region, string key, BoxStyle style = BoxStyle.Hit, string value = "", bool circle = false)
    {
        var bounds = region.Intersect(_content);
        if (bounds.Width > 0 && bounds.Height > 0) _boxes.Add(new(bounds, key, style, value, circle));
    }

    public DetectionBox[] Read(Frame frame, bool names, bool unpaired)
    {
        _boxes.Clear();
        _content = frame.Content;
        if (_content.Width < 640 || _content.Height < 360 || !_farm.Prepare(frame) ||
            _farm.Frame1080 is not { } image) return [];
        using var screen = new ScreenAnalysis(frame, _rules, _text, null, "windows", null);
        if (screen.DetectCompass() is { } mini) ReadIcons(frame, image, mini, unpaired);
        else
        {
            // Keep combat diagnostics through a missed minimap, without drawing over menus.
            if (PartyHealth.Active(frame) == 0 || !BossBar.SkillHudVisible(frame)) return [];
            var hp = PartyHealth.Read(frame);
            if (Math.Max(hp.First, Math.Max(hp.Second, hp.Third)) <= 0) return [];
        }
        if (screen.FlightKeys() is { } flying)
        {
            Add(flying, "boxes.flight");
            ReadParty(frame, null);
            return [.. _boxes];
        }
        ReadDefense(frame);
        var skills = SkillIcons.Read(image);
        if (screen.EnemyBar() is { } generic) Add(generic, "boxes.contour");
        ReadBoss(frame);
        ReadParty(frame, skills);
        var star = _farm.Star ?? CombatMarks.Star1080(frame, _rules);
        var bars = EnemyBars.Detect(image);
        var locked = star is { } s ? Target.LockedBar(bars, s.X, s.Y) : null;
        if (star is { } p)
        {
            bool high = FarmGuard.AboveView(p.X, p.Y);
            string key = _farm.Star == null
                ? high ? "boxes.lockNativeHigh" : "boxes.lockNative"
                : high ? "boxes.lockHigh" : "boxes.lock";
            Add(Box(p.X - 13, p.Y - 13, 26, 26), key, BoxStyle.Locked, $"{p.X},{p.Y}");
        }
        else Add(Box(948, 10, 24, 1), "boxes.noStar", BoxStyle.Region);
        foreach (var bar in bars)
        {
            if (bar.FixedBar) continue;
            double x = bar.CenterX - bar.TotalWidth * .5, y = bar.CenterY - bar.Height * .5;
            bool selected = bar == locked;
            if (bar.Width == 0)
            {
                Add(Box(x, y, bar.TotalWidth, bar.Height), "boxes.mobSlot",
                    selected ? BoxStyle.Locked : BoxStyle.Region, bar.FillText);
                continue;
            }
            Add(Box(x, y, bar.TotalWidth, bar.Height), "", BoxStyle.Region);
            Add(Box(x, y, bar.Width, bar.Height), selected ? "boxes.target" : "boxes.mob",
                selected ? BoxStyle.Locked : BoxStyle.Hit, bar.FillText);
        }
        if (names)
            foreach (var plate in Nameplates.Detect(image, _farm.Templates))
                Add(Box(plate.CenterX - plate.Width / 2, plate.CenterY - plate.Height / 2, plate.Width, plate.Height),
                    "boxes.name", BoxStyle.Hit, $"{plate.Score:F2}");
        var combo = ComboLabel.Find(image, _farm.Templates);
        if (_rules.Areas.TryGetValue("comboZone", out var zone))
            Add(zone.Bounds(_content), combo.HasValue ? "" : "boxes.combo", BoxStyle.Region);
        if (combo is { } match) Add(Box(match), "boxes.combo");
        if (BreakPrompt.Find(image, _farm.Templates) is { } prompt) Add(Box(prompt), "boxes.assist", BoxStyle.Warning);
        return [.. _boxes];
    }

    private void ReadDefense(Frame frame)
    {
        bool Fresh(RingDiagnostics.Cue cue, int ms) =>
            cue.Window == frame.WindowId && cue.Capture == frame.CaptureId &&
            frame.CapturedMs >= cue.At && frame.CapturedMs - cue.At <= ms;
        if (RingDiagnostics.Pending is { } pending && Fresh(pending, 220))
            Add(Box(pending.Area), pending.Status, BoxStyle.Warning, $"{pending.Elapsed} ms");
        if (RingDiagnostics.Latest is not { } cue || !Fresh(cue, 1150)) return;
        bool strip = cue.Color == RingColor.Strip;
        string label = cue.Color switch
        {
            RingColor.Red => "boxes.redRing",
            RingColor.Gold => "boxes.goldRing",
            _ => "boxes.groundStrip"
        };
        var style = cue.Status.StartsWith("boxes.skip.", StringComparison.Ordinal) ? BoxStyle.Warning : BoxStyle.Hit;
        // Keep a short receipt after the telegraph disappears. The rectangle is
        // the feet search area, not the full extent of the enemy attack.
        if (Fresh(cue, 300)) Add(Box(cue.Area), "", style, circle: !strip);
        Add(Box(660, 475, 16, 1), label, style);
        Add(Box(660, 509, 16, 1), cue.Status, style, $"{cue.Keys}  {cue.Elapsed} ms".TrimStart());
    }

    private void ReadBoss(Frame frame)
    {
        var hp = BossBar.Read(frame, bossSite: true, out int pips);
        const int width = BossReading.Right - BossReading.Left;
        var bar = Box(BossReading.Left, BossReading.Top, width, BossReading.Bottom - BossReading.Top);
        Add(bar, "boxes.boss", hp.HasValue ? BoxStyle.Hit : BoxStyle.Region,
            hp?.Ratio is double ratio ? $"{ratio:P1}" : "?");
        if (hp?.Ratio is double amount) Add(Box(BossReading.Left, BossReading.Top, width * amount, 11), "", BoxStyle.Warning);
        if (hp is { } reading) Add(Box(1221, 66, 52, 11), "boxes.dots", BoxStyle.Hit, reading.Dots.ToString());
        for (int i = 0; i < 3; i++)
            Add(Box(1221 + 20 * i, 66, 12, 11), "",
                (pips & 1 << i) != 0 ? BoxStyle.Warning : BoxStyle.Region);
        if (hp == null) return;
        var gauge = Box(BossReading.Left, BossBar.BreakTop, width, BossBar.BreakBottom - BossBar.BreakTop);
        double fraction = BossBar.BreakRatio(frame, gauge);
        Add(gauge, "boxes.white", BoxStyle.Hit, $"{fraction:P0}");
        if (fraction > 0) Add(gauge with { Width = (int)Math.Round(fraction * gauge.Width) }, "", BoxStyle.Locked);
        if (!_rules.Areas.TryGetValue("bossFury", out var zone)) return;
        var fury = zone.Bounds(_content);
        bool hit = BossBar.Fury(frame, fury, out int red, out int gold, out int needed);
        Add(fury, hit ? "boxes.furyHit" : "boxes.fury", hit ? BoxStyle.Warning : BoxStyle.Region,
            $"{red}/{needed} · {gold}/{needed / 3}");
    }

    private void ReadParty(Frame frame, SkillReadiness? skills)
    {
        var hp = PartyHealth.Read(frame);
        int active = PartyHealth.Active(frame), ult = PartyHealth.UltMask(frame);
        ReadOnlySpan<double> life = [hp.First, hp.Second, hp.Third];
        ReadOnlySpan<bool?> ready = [skills?.Q, skills?.E, skills?.R];
        for (int i = 0; i < 3; i++)
        {
            bool full = (ult & 1 << i) != 0;
            Add(PartyHealth.Strip(_content, i, false), "boxes.member", life[i] > 0 ? BoxStyle.Hit : BoxStyle.Region,
                $"{i + 1}  {life[i]:P0}");
            Add(PartyHealth.Strip(_content, i, true), full ? "boxes.ult" : "", full ? BoxStyle.Locked : BoxStyle.Region);
            int x = _content.X + (int)Math.Round(_content.Width * .9687);
            int y = _content.Y + (int)Math.Round(_content.Height * (.216 + i * .0788));
            int r = (int)Math.Round(_content.Height * .0084);
            Add(new(x - r, y - r, 2 * r, 2 * r), active == i + 1 ? "boxes.active" : "",
                active == i + 1 ? BoxStyle.Locked : BoxStyle.Region, circle: true);
            if (skills == null) continue;
            var button = SkillIcons.Regions[i];
            double radius = Math.Round(button.Radius * 1080);
            var bounds = Box(Math.Round(button.X * 1920) - radius, Math.Round(button.Y * 1080) - radius, radius * 2, radius * 2);
            Add(bounds, ready[i] switch { true => "boxes.ready", false => "boxes.cooldown", _ => "boxes.unknown" },
                ready[i] switch { true => BoxStyle.Hit, false => BoxStyle.Warning, _ => BoxStyle.Region },
                "QER"[i].ToString(), circle: true);
        }
    }

    private void ReadIcons(Frame frame, Mat image, PixelRect region, bool unpaired)
    {
        Add(region, "boxes.minimap", BoxStyle.Region, circle: true);
        bool special = false, eggSeen = false;
        if (_discovery is { } reader)
        {
            reader.InspectUnpaired = unpaired;
            double scale = region.Width / 184d;
            foreach (var hit in reader.Observe(frame, region))
            {
                if (hit.RangeBox is { } range) Add(range, "boxes.range", BoxStyle.Region);
                bool egg = hit.Kind == DiscoveryVision.Egg;
                eggSeen |= egg;
                special |= !egg;
                int w = egg ? 19 : 21;
                int X(double v) => (int)Math.Round(v * scale);
                Add(new(region.X + X(92 + Compass.OffsetX + hit.Dx - (w - 1) * .5),
                    region.Y + X(92 + Compass.OffsetY + hit.Dy - 11), X(w), X(23)),
                    egg ? "boxes.egg" : "boxes.special", BoxStyle.Discovery, $"{hit.Score:F2}");
            }
            foreach (var (kind, rect, score) in reader.WorldBoxes!)
            {
                int Scale(int v) => (int)Math.Round(v * _content.Height / 1080d);
                string key = kind == DiscoveryVision.Egg
                    ? eggSeen ? "boxes.eggWorld" : "boxes.eggWorldOnly"
                    : special ? "boxes.specialWorld" : "boxes.specialWorldOnly";
                Add(new(_content.X + Scale(rect.X), _content.Y + Scale(rect.Y), Scale(rect.Width), Scale(rect.Height)),
                    key, BoxStyle.Discovery, $"{score:F2}");
            }
        }
        if (unpaired && !special && new SpecialKibo(_farm.Templates.Special).Detect(image) is { Bounds1080: { } crop } hitS)
            Add(Box(crop), hitS.Channel == "farmShiny.hit.minimap" ? "boxes.miniS" : "boxes.worldS",
                BoxStyle.Discovery, $"{hitS.Confidence:F2}");
    }

    public void Dispose()
    {
        _farm.Dispose();
        _rules.Dispose();
        _discovery?.Dispose();
    }
}
