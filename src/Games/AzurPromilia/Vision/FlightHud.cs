using Apap.Core;

namespace Apap.Games.AzurPromilia.Vision;

/// <summary>Single in-flight crop. Only the control loop may commit a completed reading.</summary>
internal sealed class FlightHud(ReadText read, string locale, FlightSpeed speed, Func<bool>? sprint)
{
    private long _blockedUntil, _next, _foodAt, _at, _capture;
    private Task<int>? _pending;

    public void Observe(Frame frame, Scene scene, RunContext run, CancellationToken token, bool cruising)
    {
        long now = frame.CapturedMs;
        if (sprint?.Invoke() == true) _blockedUntil = now + 3000;
        if (!scene.Flying || scene.InCombat || scene.Page != "ap.world" || scene.Overlay != null ||
            now < _blockedUntil || now < _foodAt) return;
        _foodAt = now + 350;
        var area = frame.Content;
        double scale = area.Height / 1080d;
        int X(int x) => area.Center.X + (int)Math.Round((x - 960) * scale);
        int Y(int y) => area.Y + (int)Math.Round(y * scale);
        double food = Food(frame, X(1118), Y(836));
        speed.Food(food);
        if (_pending is { IsCompleted: true } result)
        {
            _pending = null;
            if (result.IsCompletedSuccessfully && _capture == frame.CaptureId && _at >= _blockedUntil && now - _at < 2500 &&
                result.Result is > 0 and var panel && speed.Observe(_at, panel, DateTimeOffset.UtcNow))
                run.Log.Add("nav.flightSpeed", $"panel={panel} base={speed.Estimate?.Base} stacking={speed.Estimate?.Stacking}");
        }
        if (!cruising || food != 1 || _pending != null || now < _next || frame.Retain() is not { } copy) return;
        _at = now;
        _capture = frame.CaptureId;
        _next = now + 3000;
        var box = new PixelRect(X(1120), Y(780), X(1300) - X(1120), Y(822) - Y(780));
        _pending = Task.Run(async () =>
        {
            using var owned = copy;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(1200);
            try
            {
                var hits = await read(owned, box, locale, timeout.Token).ConfigureAwait(false);
                var values = hits.Select(h => h.Text.Replace(" ", "").Trim())
                    .Where(s => s.Length is 3 or 4 && s.All(char.IsAsciiDigit))
                    .Select(s => int.Parse(s, System.Globalization.CultureInfo.InvariantCulture))
                    .Where(v => v is >= 300 and <= 2500).ToArray();
                return values.Length == 1 ? values[0] : 0;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return 0; }
        });
    }

    private static double Food(Frame frame, int x, int y)
    {
        if (x < 2 || x + 2 >= frame.Width || y < 1 || y + 1 >= frame.Height) return 0;
        int green = 0, yellow = 0, red = 0;
        for (int j = y - 1; j <= y + 1; j++)
        for (int i = x - 2; i <= x + 2; i++)
        {
            int k = j * frame.Stride + 4 * i;
            int b = frame.Pixels[k], g = frame.Pixels[k + 1], r = frame.Pixels[k + 2];
            if (Math.Abs(r - 73) <= 22 && Math.Abs(g - 209) <= 22 && Math.Abs(b - 159) <= 22) green++;
            else if (r >= 233 && g >= 213 && Math.Abs(b - 167) <= 22) yellow++;
            else if (r >= 160 && r - g >= 75 && r - b >= 75 && Math.Abs(g - b) < 35) red++;
        }
        return green >= 9 ? 1 : yellow >= 9 ? .8 : red >= 9 ? .5 : 0;
    }
}
