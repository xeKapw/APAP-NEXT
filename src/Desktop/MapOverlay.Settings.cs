using System.Windows;
using System.Windows.Media;
using WikiMap = Apap.Games.AzurPromilia.WikiMap;

namespace Apap.Desktop;

internal sealed partial class MapOverlay
{
    private static Brush Green => DesktopTheme.Brush("Green");
    private static Brush Pale => DesktopTheme.Brush("Active");
    private static Brush Muted => DesktopTheme.Brush("Sub");
    private static Brush Paper => DesktopTheme.Brush("Panel");
    private static Brush Fore => DesktopTheme.Brush("Ink");
    private static Brush Primary => DesktopTheme.Brush("Primary");
    private static Brush OnPrimary => DesktopTheme.Brush("OnPrimary");
    private Pen Edge { get; set; } = new(DesktopTheme.Brush("Stroke"), 1);
    private static readonly string[][] Sections = [
        ["chest", "daily_chest", "astraxiom", "wumi", "viewpoint", "reading"],
        ["challenge", "kibo_puzzle", "repair", "altar_part", "other_play"],
        ["kibo", "refresh_egg", "fixed_egg"]
    ];
    private readonly List<(Rect Bounds, Action Click)> _controls = [];
    private bool _drawer, _display;
    private int _section;
    private double _scale;
    private Point _origin;
    private DrawingGroup? _settingsDrawing;
    private (bool Open, bool Display, int Tab, OverlayOptions? Options, object? Icons, double Dpi) _settingsKey;

    private bool ClickSettings(Point p)
    {
        if (_scale <= 0) return false;
        var local = new Point((p.X - _origin.X) / _scale, (p.Y - _origin.Y) / _scale);
        foreach (var control in _controls)
        {
            if (!control.Bounds.Contains(local)) continue;
            _selected = null;
            try { control.Click(); }
            catch (Exception error) { workspace.NoteFault(error); }
            InvalidateVisual();
            return true;
        }
        _drawer = false;
        return false;
    }

    // Compass hub in the 1920×1080 game client, relative to the inset overlay.
    private Point GearCenter(PixelRect content)
    {
        double scale = content.Height / 1080.0;
        return new(content.X + 119 * scale - (_area.X - _client.X),
            content.Bottom - 80 * scale - (_area.Y - _client.Y));
    }

    private void DrawSettings(DrawingContext dc, double w, double h, OverlaySample sample)
    {
        var hub = GearCenter(sample.Content);
        _scale = Math.Min(1, Math.Min((w - hub.X) / 344, hub.Y / 544));
        _scale = Math.Min(_scale, Math.Min(hub.X, h - hub.Y) / 24);
        if (_scale <= 0) return;
        _origin = new(hub.X - 24 * _scale, hub.Y - 528 * _scale);
        dc.PushTransform(new TranslateTransform(_origin.X, _origin.Y));
        dc.PushTransform(new ScaleTransform(_scale, _scale));
        var key = (_drawer, _display, _section, workspace.DisplayOptions, sample.Icons, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        if (_settingsDrawing == null || _settingsKey != key)
        {
            _controls.Clear();
            var group = new DrawingGroup();
            using (var ctx = group.Open()) BuildSettings(ctx, sample);
            group.Freeze();
            _settingsDrawing = group;
            _settingsKey = key;
        }
        dc.DrawDrawing(_settingsDrawing);
        dc.Pop(); dc.Pop();
    }

    private void BuildSettings(DrawingContext dc, OverlaySample sample)
    {
        var center = new Point(24, 528);
        dc.DrawEllipse(_drawer ? Primary : Paper, Edge, center, 23, 23);
        var gear = _drawer ? OnPrimary : Green;
        dc.DrawEllipse(null, new Pen(gear, 5), center, 8, 8);
        for (int i = 0; i < 8; i++)
        {
            double angle = i * Math.PI / 4;
            var v = new Vector(Math.Cos(angle), Math.Sin(angle));
            dc.DrawLine(new Pen(gear, 4), center + v * 9, center + v * 13);
        }
        _controls.Add((new(0, 504, 48, 48), () => _drawer = !_drawer));
        if (_drawer) Panel(dc, sample);
    }

    private void Panel(DrawingContext dc, OverlaySample sample)
    {
        var o = workspace.DisplayOptions;
        var panel = new Rect(0, 0, 352, 492);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(42, 18, 38, 48)), null, new(0, 4, 352, 492), 18, 18);
        dc.DrawRoundedRectangle(Paper, Edge, panel, 18, 18);
        void Label(string key, int x, int y, double size = 14, Brush? color = null) =>
            dc.DrawText(Text(Program.Text("hud." + key), size, color ?? Fore), new(x, y));
        void Box(int x, int y, bool on, Action click, int width = 48)
        {
            dc.DrawRoundedRectangle(on ? Primary : Paper, on ? null : Edge, new(x - 9, y - 9, 18, 18), 5, 5);
            if (on)
            {
                var pen = new Pen(OnPrimary, 2);
                dc.DrawLine(pen, new(x - 5, y), new(x - 1, y + 4));
                dc.DrawLine(pen, new(x - 1, y + 4), new(x + 5, y - 4));
            }
            int half = y > 340 ? 12 : 14;
            _controls.Add((new(x - 20, y - half, width, 2 * half), click));
        }
        void Save(OverlayOptions next) => workspace.SaveOverlay(next);
        void Columns(int y)
        {
            Label("miniLayers", 165, y, 12, Muted);
            Label("largeLayers", 224, y, 12, Muted);
            Label("trackIcon", 277, y, 12, Green);
        }
        void Tracking(string layer, int y, bool visible)
        {
            var tracked = o.TrackedLayers ?? [];
            bool on = visible && tracked.Contains(layer);
            Box(302, y, on, () =>
            {
                var next = o with { TrackedLayers = on ? tracked.Where(k => k != layer).ToArray() : [.. tracked.Except([layer]), layer] };
                if (!visible) next = layer switch
                {
                    "discovery.special" => next with { Special = true, LargeSpecial = o.LargeSpecial ?? o.Special },
                    "discovery.egg" => next with { Egg = true, LargeEgg = o.LargeEgg ?? o.Egg },
                    _ => next with { MiniLayers = [.. o.MiniLayers ?? [], layer] }
                };
                Save(next);
            });
        }
        void Button(Rect bounds, string text, Action? click, bool active = false)
        {
            dc.DrawRoundedRectangle(active ? Primary : Paper, active ? null : Edge, bounds, 8, 8);
            Glyph(dc, new(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2), text, 14,
                active ? OnPrimary : click == null ? Muted : Fore);
            if (click != null) _controls.Add((bounds, click));
        }
        Button(new(14, 8, 132, 32), Program.Text("hud.layerSettings"), () => _display = false, !_display);
        Button(new(152, 8, 144, 32), Program.Text("hud.displaySettings"), () => _display = true, _display);
        Glyph(dc, new(326, 24), "×", 20, Muted);
        _controls.Add((new(304, 2, 46, 42), () => _drawer = false));
        dc.DrawRoundedRectangle(Pale, null, new(14, 46, 324, 40), 12, 12);
        Box(36, 66, o.Mini, () => Save(o with { Mini = !o.Mini }), 154);
        Label("mini", 54, 56);
        Box(198, 66, o.Large, () => Save(o with { Large = !o.Large }), 154);
        Label("large", 216, 56);
        if (_display)
        {
            void Step(string key, int y, int value, string unit, int[] values, Action<int> set)
            {
                Label(key, 20, y - 10);
                int prev = Array.FindLastIndex(values, v => v < value);
                int next = Array.FindIndex(values, v => v > value);
                Button(new(178, y - 16, 36, 32), "−", prev < 0 ? null : () => set(values[prev]));
                Glyph(dc, new(258, y), $"{value}{unit}", 14, Fore);
                Button(new(302, y - 16, 36, 32), "+", next < 0 ? null : () => set(values[next]));
            }
            Label("largeLayers", 18, 94, 15, Green);
            Step("icon", 134, o.Icon, " px", [16, 20, 24, 28, 32, 36, 40, 48], v => Save(o with { Icon = v }));
            dc.DrawLine(Edge, new(16, 158), new(336, 158));
            Label("miniLayers", 18, 166, 15, Green);
            Step("size", 206, o.Size, " px", [160, 240, 280, 320, 360, 400, 480, 560, 640], v => Save(o with { Size = v }));
            Step("range", 246, o.Range, " m", [100, 150, 200, 300, 400, 500, 600, 800, 1000, 1200], v => Save(o with { Range = v }));
            Step("opacity", 286, o.Opacity, "%", [30, 50, 65, 75, 85, 90, 95, 100], v => Save(o with { Opacity = v }));
            Box(30, 328, o.Locked, () => Save(o with { Locked = !o.Locked }), 156);
            Label("locked", 50, 318);
            Button(new(178, 312, 160, 32), Program.Text("hud.reset"), () => workspace.SaveOverlay(o, reset: true));
            dc.DrawLine(Edge, new(16, 354), new(336, 354));
            Label("nearestTarget", 18, 362, 15, Green);
            void Target(string mode, int x, int y, int width) =>
                Button(new(x, y, width, 34), Program.Text("hud.target." + mode),
                    () => Save(o with { TargetMode = mode }), o.TargetMode == mode);
            Target("special", 14, 390, 104);
            Target("egg", 124, 390, 104);
            Target("none", 234, 390, 104);
            Target("both", 14, 432, 158);
            if (o.CustomTargets?.Any(t => t.Length > 0) == true)
                Target("custom", 178, 432, 160);
            else Label("setupCustom", 182, 440, 12, Muted);
            _controls.Add((panel, () => { }));
            return;
        }
        Label("builtin", 18, 95, 15, Green); Columns(97);
        Label("special", 20, 121); Label("egg", 20, 149);
        bool special = o.LargeSpecial ?? o.Special, egg = o.LargeEgg ?? o.Egg;
        Box(183, 131, o.Special, () => Save(o with { Special = !o.Special, LargeSpecial = special }));
        Box(242, 131, special, () => Save(o with { LargeSpecial = !special }));
        Tracking("discovery.special", 131, o.Special);
        Box(183, 159, o.Egg, () => Save(o with { Egg = !o.Egg, LargeEgg = egg }));
        Box(242, 159, egg, () => Save(o with { LargeEgg = !egg }));
        Tracking("discovery.egg", 159, o.Egg);
        Label("planned", 20, 177); Label("trail", 20, 205);
        Box(183, 187, o.Planned, () => Save(o with { Planned = !o.Planned }));
        Box(183, 215, o.Trail, () => Save(o with { Trail = !o.Trail }));
        dc.DrawLine(Edge, new(16, 234), new(336, 234));
        Label("extended", 18, 240, 15, Green);
        Box(177, 251, o.HideCollected, () => Save(o with { HideCollected = !o.HideCollected }), 180);
        Label("hide", 194, 242, 12);
        Label("attribution", 18, 261, 12, Muted);
        if (sample.Icons == null) Label("getResources", 18, 340, 13, Muted);
        else
        {
            string[] groups = ["collect", "play", "creature"];
            for (int i = 0; i < groups.Length; i++)
            {
                int index = i;
                var tab = new Rect(16 + i * 108, 284, 104, 28);
                dc.DrawRoundedRectangle(i == _section ? Pale : Paper, Edge, tab, 10, 10);
                Glyph(dc, new(tab.X + 52, tab.Y + tab.Height / 2), Program.Text("hud." + groups[i]), 13, i == _section ? Green : Muted);
                _controls.Add((tab, () => _section = index));
            }
            Label("layer", 20, 318, 12, Muted);
            Columns(318);
            int y = 353;
            foreach (var layer in Sections[_section])
            {
                if (sample.Icons.TryGetValue(WikiMap.Icon(layer), out var image))
                {
                    dc.DrawEllipse(Category(layer), null, new(27, y), 10, 10);
                    double ratio = 13.0 / Math.Max(image.PixelWidth, image.PixelHeight);
                    double dx = image.PixelWidth * ratio / 2, dy = image.PixelHeight * ratio / 2;
                    dc.DrawImage(image, new Rect(27 - dx, y - dy, dx * 2, dy * 2));
                }
                Label("layer." + layer, 44, y - 9, 13);
                string[] Flip(string[]? list) => list?.Contains(layer) == true ? list.Where(k => k != layer).ToArray() : [.. list ?? [], layer];
                Box(183, y, o.MiniLayers?.Contains(layer) == true, () => Save(o with { MiniLayers = Flip(o.MiniLayers) }));
                Box(242, y, o.LargeLayers?.Contains(layer) == true, () => Save(o with { LargeLayers = Flip(o.LargeLayers) }));
                Tracking(layer, y, o.MiniLayers?.Contains(layer) == true);
                y += 24;
            }
            if (_section == 2)
            {
                var button = new Rect(16, 422, 320, 32);
                dc.DrawRoundedRectangle(Pale, null, button, 9, 9);
                Label("species", 28, 428, 14, Green);
                var count = o.SpeciesSlots?.Count(n => !string.IsNullOrEmpty(n)) ?? 0;
                var status = o.ShowAllSpecies ? Program.Text("hud.showAll") : $"{count} / {WikiMap.SlotCount}";
                Glyph(dc, new(252, 438), status, 13, Green);
                Glyph(dc, new(319, 438), "›", 18, Green);
                _controls.Add((button, OpenSpecies));
                Box(28, 471, o.ShowAllSpecies, () => Save(o with { ShowAllSpecies = !o.ShowAllSpecies }), 320);
                Label("showAll", 46, 462, 13);
            }
        }
        _controls.Add((panel, () => { }));
    }
}
