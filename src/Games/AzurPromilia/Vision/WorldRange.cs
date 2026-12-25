using Apap.Core;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Vision;

/// <summary>One bounded background batch. Each crop stays with its original frame and track.</summary>
internal sealed class WorldRange(ReadText read, string locale)
{
    private Task<List<(string Track, int Meters)>>? _pending;
    private long _at, _next;
    private long? _capture;

    public void Reset() => _capture = null;

    public void Collect(DiscoverySurvey survey, Frame frame, PatrolSurvey? patrol)
    {
        if (_pending is not { IsCompleted: true } task) return;
        _pending = null;
        if (_capture != frame.CaptureId || frame.CapturedMs - _at >= 1600 || !task.IsCompletedSuccessfully) return;
        foreach (var (track, meters) in task.Result)
        {
            if (patrol != null) patrol.AttachRange(track, _at, meters);
            else survey.AttachRange(track, _at, meters);
        }
    }

    public void Schedule(Frame frame, TrackedIcon[] seen)
    {
        if (_pending != null || frame.CapturedMs < _next || !seen.Any(s => s.Hit.RangeBox != null) ||
            frame.Retain() is not { } copy) return;
        _capture = frame.CaptureId;
        _at = frame.CapturedMs;
        _next = _at + 450;
        _pending = Task.Run(async () =>
        {
            using var owned = copy;
            using var timeout = new CancellationTokenSource(1000);
            var results = new List<(string, int)>();
            foreach (var icon in seen)
            {
                if (!icon.Hit.InWorld || icon.Hit.RangeBox is not { } box) continue;
                try
                {
                    using var label = Enlarge(owned, box);
                    int meters = await Read(label, label.Content, timeout.Token).ConfigureAwait(false);
                    if (meters == 0) meters = await Read(owned, box, timeout.Token).ConfigureAwait(false);
                    if (meters > 0) results.Add((icon.Track, meters));
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) { /* Other crops remain independent. */ }
            }
            return results;
        });
    }

    // Small white HUD text often vanishes into terrain at native window resolution.
    private static Frame Enlarge(Frame frame, PixelRect box)
    {
        using var view = frame.View();
        using var crop = view.Crop(box);
        using var scaled = new Mat();
        using var ink = new Mat();
        Cv2.Resize(crop, scaled, new Size(210, 105), interpolation: InterpolationFlags.Linear);
        Cv2.InRange(scaled, new Scalar(160, 160, 160, 0), Scalar.All(255), ink);
        Cv2.BitwiseNot(ink, ink);
        Cv2.CvtColor(ink, scaled, ColorConversionCodes.GRAY2BGRA);
        var data = new byte[scaled.Width * scaled.Height * 4];
        System.Runtime.InteropServices.Marshal.Copy(scaled.Data, data, 0, data.Length);
        return new(frame.WindowId, frame.Sequence, frame.CapturedMs, scaled.Width, scaled.Height,
            scaled.Width * 4, data, new(0, 0, scaled.Width, scaled.Height), frame.Source, pooled: false);
    }

    private async ValueTask<int> Read(Frame frame, PixelRect box, CancellationToken token)
    {
        var lines = await read(frame, box, locale, token).ConfigureAwait(false);
        if (lines.Count != 1 || Math.Abs(lines[0].Bounds.Center.X - box.Center.X) > box.Width * .2) return 0;
        string text = lines[0].Text.Trim().Replace(" ", "");
        if (text.Length is < 2 or > 4 || text[^1] is not ('m' or 'M') || text[0] == '0') return 0;
        return int.TryParse(text.AsSpan(0, text.Length - 1), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out int meters) && meters is >= 30 and <= 175
            ? meters : 0;
    }
}
