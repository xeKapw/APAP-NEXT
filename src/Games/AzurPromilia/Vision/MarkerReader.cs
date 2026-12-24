using Apap.Core;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Vision;

public sealed partial class GameVision
{
    private IReadOnlyList<TextHit>? ReadModel(Mat pixels, PixelRect area, CancellationToken token, bool singleLine)
    {
        if (!modelLoaded)
        {
            modelLoaded = true;
            model = LineReader.Open(modelRoot, rules);
        }
        return model?.Read(pixels, area, token, singleLine);
    }

    internal async ValueTask<(int Meters, string Engine)> ReadMarkerAsync(
        Frame frame, PixelRect box, string kind, CancellationToken token)
    {
        int maximum = kind == "pin" ? 250 : 175;
        using var source = frame.View();
        // The icon already locates a single line.
        var line = ReadModel(source, box, token, singleLine: true);
        if (line is [{ Score: >= .9 }] && MarkerGeometry.Parse(line, box, 1, maximum) is > 0 and var meters)
            return (meters, "ppocrv6-small");
        // Foliage and the flag's lower chevron can append a glyph after the unit.
        // Require a complete, high-confidence second read with the same number and unit.
        if (kind == "pin" && line is [var original])
        {
            bool valid = MarkerGeometry.Parse(line, box, 1, maximum) > 0;
            var tight = box with { Height = valid ? box.Height * 5 / 6 : box.Height * 3 / 4 };
            var retry = ReadModel(source, tight, token, singleLine: true);
            if (retry is [{ Score: >= .9 }] && MarkerGeometry.Parse(retry, tight, 1, maximum) is > 0 and var tentative &&
                MarkerGeometry.ConfirmsDistance(original.Text, tentative))
                return (tentative, "ppocrv6-small-tight");
        }

        token.ThrowIfCancellationRequested();
        using var patch = source.Crop(box);
        // Against foliage the recognizer may see extra digits. Keep the complete white
        // text footprint, including the leading digit and unit, before trying system OCR.
        if (ReadWhite(patch, maximum, token) is > 0 and var white)
            return (white, "ppocrv6-small-white");
        // Keep the system reader's input at least as large as a doubled 1080p crop.
        double scale = Math.Max(2, 72d / box.Height);
        int width = (int)Math.Round(box.Width * scale), height = (int)Math.Round(box.Height * scale);
        using var crop = new Frame(frame.WindowId, frame.Sequence, frame.CapturedMs,
            width, height, width * 4, new byte[width * height * 4],
            new(0, 0, width, height), frame.Source, pooled: false);
        using var enlarged = crop.View();
        Cv2.Resize(patch, enlarged, new Size(width, height), interpolation: InterpolationFlags.Cubic);
        var lines = await readText(crop, crop.Content, rules.Locale, token).ConfigureAwait(false);
        int fallback = lines is [{ Score: >= .65 }] ? MarkerGeometry.Parse(lines, crop.Content, 1, maximum) : 0;
        return (fallback, "windows");
    }

    private int ReadWhite(Mat patch, int maximum, CancellationToken token)
    {
        int pad = Math.Max(1, patch.Height / 6);
        using var text = new Mat(patch, new Rect(0, pad, patch.Width, patch.Height - pad));
        using var mask = text.InRange(new Scalar(160, 160, 160, 0), Scalar.All(255));
        var ink = Cv2.BoundingRect(mask);
        if (ink.Width < patch.Width * .15 || ink.Width > patch.Width * .75 ||
            ink.Height < patch.Height * .18 || ink.Height > patch.Height * .65 ||
            Math.Abs(ink.X + ink.Width * .5 - patch.Width * .5) > patch.Width * .2) return 0;
        var box = new PixelRect(ink.X - pad, ink.Y - pad, ink.Width + 2 * pad, ink.Height + 2 * pad)
            .Intersect(new(0, 0, text.Width, text.Height));
        using var clean = mask.CvtColor(ColorConversionCodes.GRAY2BGRA);
        var line = ReadModel(clean, box, token, singleLine: true);
        return line is [{ Score: >= .9 }] ? MarkerGeometry.Parse(line, box, 1, maximum) : 0;
    }

}
