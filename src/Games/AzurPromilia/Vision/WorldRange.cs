using Apap.Core;

namespace Apap.Games.AzurPromilia.Vision;

/// <summary>Optional evidence for one identified rim marker on one captured frame.</summary>
internal sealed class WorldRange(ReadText read, string locale)
{
    private Task<int>? _pending;
    private string? _track;
    private long _at, _capture, _next;

    public void Reset() => _track = null;

    public void Collect(DiscoverySurvey survey, Frame frame)
    {
        if (_pending is not { IsCompleted: true } task) return;
        _pending = null;
        if (_track != null && _capture == frame.CaptureId && frame.CapturedMs - _at < 1600 &&
            task.IsCompletedSuccessfully && task.Result > 0)
            survey.AttachRange(_track, _at, task.Result);
    }

    public void Schedule(Frame frame, PixelRect box, string track)
    {
        if (_pending != null || frame.CapturedMs < _next || frame.Retain() is not { } copy) return;
        _track = track;
        _capture = frame.CaptureId;
        _at = frame.CapturedMs;
        _next = _at + 450;
        _pending = Task.Run(async () =>
        {
            using var owned = copy;
            using var timeout = new CancellationTokenSource(1000);
            try
            {
                var lines = await read(owned, box, locale, timeout.Token).ConfigureAwait(false);
                if (lines.Count != 1 || Math.Abs(lines[0].Bounds.Center.X - box.Center.X) > box.Width * .2) return 0;
                string text = lines[0].Text.Trim().Replace(" ", "");
                if (text.Length is < 2 or > 4 || text[^1] is not ('m' or 'M') || text[0] == '0') return 0;
                return int.TryParse(text.AsSpan(0, text.Length - 1), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out int meters) && meters is >= 30 and <= 175
                    ? meters : 0;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return 0; }
        });
    }
}
