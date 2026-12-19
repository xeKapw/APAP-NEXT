using Apap.Core;

namespace Apap.Windows;

public sealed partial class GameDevice
{
    public bool ScreenshotKeyReady => _input.ScreenshotKeyReady;

    // A manual shot never binds the input owner, takes focus or starts the task capture pump.
    public Frame CaptureOnce(DeviceOptions options, CancellationToken cancel)
    {
        using var dpi = new WindowTarget.PhysicalPixels();
        var handle = WindowTarget.Find(options);
        if (!WindowTarget.TryMeasure(handle, out var client)) throw new DataError("shot.missing");
        if (client.Width <= 0 || client.Height <= 0) throw new DataError("device.minimized");

        using (var current = Acquire())
        {
            if (current != null && current.WindowId == handle &&
                current.Width == client.Width && current.Height == client.Height &&
                current.CaptureId == Status.CaptureId && current.Retain() is { } latest)
                return latest;
        }

        foreach (var mode in Sources(options.Capture))
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                using var source = Capture.Open(mode, client);
                long until = Environment.TickCount64 + 900;
                do
                {
                    cancel.ThrowIfCancellationRequested();
                    if (!WindowTarget.TryMeasure(handle, out var now) || !client.Matches(now))
                        throw new DataError("shot.changed");
                    using var frame = source.Read(now, 0);
                    if (frame != null)
                    {
                        if (frame.Content.Width > 0 && frame.Retain() is { } image) return image;
                        if (mode is CaptureMode.Gdi or CaptureMode.PrintWindow) break;
                    }
                    cancel.WaitHandle.WaitOne(15);
                } while (Environment.TickCount64 < until);
            }
            catch (Exception error) when (error is not (OperationCanceledException or DataError or OutOfMemoryException))
            {
                // A channel may be unsupported, unavailable or obscured. Try the next window source.
            }
        }
        throw new DataError(RequiresElevation(options) ? "shot.elevation" : "shot.unavailable");
    }
}
