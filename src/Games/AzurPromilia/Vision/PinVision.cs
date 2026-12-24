using Apap.Core;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Vision;

// Use the player HUD only while stationary. Multiple plausible flags invalidate the observation.
internal sealed class PinVision : IDisposable
{
    private readonly Mat _gray, _mask;
    private readonly GameVision _vision;

    private PinVision(Mat icon, GameVision vision)
    {
        _gray = icon.Gray();
        using var alpha = icon.ExtractChannel(3);
        _mask = alpha.Threshold(64, 255, ThresholdTypes.Binary);
        _vision = vision;
    }

    internal static PinVision? Open(string? root, GameVision vision, string locale)
    {
        if (locale != "zh-CN") return null;
        const string name = "custom_pin_flag_rgba.png";
        var file = Path.Combine(AppContext.BaseDirectory, "content", "games", GameLibrary.GameId, "icons", "common", name);
        if (!File.Exists(file) && root != null) file = Path.Combine(root, "navigation", name);
        if (!File.Exists(file)) return null;
        try
        {
            using var icon = Cv2.ImDecode(File.ReadAllBytes(file), ImreadModes.Unchanged);
            return icon.Channels() == 4 && icon.Width is >= 8 and <= 96 && icon.Height is >= 8 and <= 96
                ? new(icon, vision) : null;
        }
        catch (Exception ex) when (ex is OpenCVException or IOException or UnauthorizedAccessException) { return null; }
    }

    internal ValueTask<(int Meters, string Engine)> ReadAsync(Frame frame, PixelRect box, CancellationToken token) =>
        _vision.ReadMarkerAsync(frame, box, "pin", token);

    // null = invalid/ambiguous. Empty rectangle = no flag visible before creating our own.
    internal PixelRect? Find(Frame frame, bool inspectFoot = false)
    {
        var c = frame.Content;
        double sy = c.Height / 1080d;
        int Y(double y) => (int)Math.Round(y * sy);
        var view = new MarkerGeometry(c, Pin: true);
        var roi = view.SearchArea();
        if (sy < .5 || roi.Width < 180 || roi.Height < 180) return null;
        using var source = frame.View();
        using var crop = source.Crop(roi);
        using var gray = crop.Gray();
        using var tpl = _gray.Resize(default, sy, sy, InterpolationFlags.Area);
        using var mask = _mask.Resize(tpl.Size(), interpolation: InterpolationFlags.Nearest);
        using var white = tpl.Threshold(165, 255, ThresholdTypes.Binary);
        Cv2.BitwiseAnd(white, mask, white);
        int count = Cv2.CountNonZero(white);
        if (count < 4) return null;
        using var small = gray.Resize(default, .5, .5, InterpolationFlags.Area);
        using var shape = tpl.Resize(default, .5, .5, InterpolationFlags.Area);
        using var opacity = mask.Resize(shape.Size(), interpolation: InterpolationFlags.Nearest);
        using var scores = new Mat();
        Cv2.MatchTemplate(small, shape, scores, TemplateMatchModes.CCoeffNormed, opacity);
        Cv2.PatchNaNs(scores, -1);
        Cv2.Threshold(scores, scores, 1.001, 0, ThresholdTypes.TozeroInv);
        MarkerSearch.Limit(scores, view, roi, tpl, 2);
        PixelRect found = default;
        for (int i = 0; i < 8; i++)
        {
            Cv2.MinMaxLoc(scores, out _, out double score, out _, out var hit);
            if (score < .58) break;
            Cv2.Circle(scores, hit, Math.Max(6, Y(8)), Scalar.All(-1), -1);
            int pad = Math.Max(6, Y(6));
            var area = new PixelRect(2 * hit.X - pad, 2 * hit.Y - pad, tpl.Width + pad * 2, tpl.Height + pad * 2)
                .Intersect(new(0, 0, gray.Width, gray.Height));
            if (area.Width < tpl.Width || area.Height < tpl.Height) continue;
            using var local = gray.Crop(area);
            using var fine = new Mat();
            Cv2.MatchTemplate(local, tpl, fine, TemplateMatchModes.CCoeffNormed, mask);
            Cv2.MinMaxLoc(fine, out _, out double confidence, out _, out var peak);
            if (!double.IsFinite(confidence) || confidence is < .72 or > 1.001) continue;
            using var patch = new Mat(local, new Rect(peak.X, peak.Y, tpl.Width, tpl.Height));
            using var bright = patch.Threshold(179, 255, ThresholdTypes.Binary);
            Cv2.BitwiseAnd(bright, white, bright);
            if (Cv2.CountNonZero(bright) < count * .55) continue;
            int x = roi.X + area.X + peak.X + tpl.Width / 2, y = roi.Y + area.Y + peak.Y + tpl.Height / 2;
            if (view.Label(x, y) is not { } label) continue;
            if (found.Width > 0) return null;
            found = label;
        }
        if (found.Width != 0 || !inspectFoot) return found;

        // A small flag against busy scenery can miss the half-size top eight. Do not
        // relax the full-size template or white-foreground checks for an underfoot pin.
        var foot = Foot(c);
        using var focused = source.Crop(foot);
        using var mono = focused.Gray();
        if (mono.Width < tpl.Width || mono.Height < tpl.Height) return found;
        using var full = new Mat();
        Cv2.MatchTemplate(mono, tpl, full, TemplateMatchModes.CCoeffNormed, mask);
        Cv2.PatchNaNs(full, -1);
        Cv2.Threshold(full, full, 1.001, 0, ThresholdTypes.TozeroInv);
        for (int i = 0; i < 8; i++)
        {
            Cv2.MinMaxLoc(full, out _, out double confidence, out _, out var peak);
            if (confidence < .72) break;
            Cv2.Circle(full, peak, Math.Max(6, Y(10)), Scalar.All(-1), -1);
            using var patch = new Mat(mono, new Rect(peak.X, peak.Y, tpl.Width, tpl.Height));
            using var bright = patch.Threshold(179, 255, ThresholdTypes.Binary);
            Cv2.BitwiseAnd(bright, white, bright);
            if (Cv2.CountNonZero(bright) < count * .55) continue;
            if (view.Label(foot.X + peak.X + tpl.Width / 2, foot.Y + peak.Y + tpl.Height / 2) is not { } label)
                continue;
            if (found.Width > 0) return null;
            found = label;
        }
        return found;
    }

    private static PixelRect Foot(PixelRect c)
    {
        int Scale(int v) => (int)Math.Round(v * c.Height / 1080d);
        return new PixelRect(c.Center.X - Scale(180), c.Y + Scale(740), Scale(360), Scale(270)).Intersect(c);
    }

    public void Dispose()
    {
        _gray.Dispose();
        _mask.Dispose();
    }
}
