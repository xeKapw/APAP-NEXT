using OpenCvSharp;
using System.Windows.Media.Imaging;

namespace Apap.Desktop;

internal sealed partial class Workbench
{
    private sealed record ShotResult(int Sequence, string? File, string? Error);
    private volatile ShotResult _shot = new(0, null, null);
    private int _savingShot;
    private readonly CancellationTokenSource _shotStop = new();
    private string ShotFolder => Path.Combine(_root, "screenshots");

    private void ScreenshotShortcut()
    {
        // The input thread only queues work. Encoding and disk I/O never delay key releases.
        ThreadPool.QueueUserWorkItem(_ => SaveScreenshot());
    }

    private bool SaveScreenshot()
    {
        if (Interlocked.Exchange(ref _savingShot, 1) != 0) return false;
        try
        {
            var cancel = _shotStop.Token;
            cancel.ThrowIfCancellationRequested();
            using var frame = _device.CaptureOnce(_settings.Device, cancel);
            string name = WriteScreenshot(ShotFolder, frame, cancel);
            _shot = new(_shot.Sequence + 1, name, null);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception error)
        {
            string key = error switch
            {
                DataError issue => issue.Key,
                UnauthorizedAccessException => "storage.access",
                _ => "shot.failed"
            };
            _shot = new(_shot.Sequence + 1, _shot.File, key);
            return false;
        }
        finally { Volatile.Write(ref _savingShot, 0); }
    }

    // Keep the original client origin, including any in-game letterboxing used for calibration.
    internal static string WriteScreenshot(string folder, Frame frame, CancellationToken cancel)
    {
        string name = $"APAP_{DateTime.Now:yyyyMMdd_HHmmss_fff}_{frame.Width}x{frame.Height}.png";
        using var raw = Mat.FromPixelData(frame.Height, frame.Width, MatType.CV_8UC4, frame.Pixels, frame.Stride);
        using var image = new Mat();
        Cv2.CvtColor(raw, image, ColorConversionCodes.BGRA2BGR);
        var data = image.ToBytes(".png", [new ImageEncodingParam(ImwriteFlags.PngCompression, 1)]);
        cancel.ThrowIfCancellationRequested();
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, name);
        string temp = Path.Combine(folder, Path.GetRandomFileName());
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.Write(data);
            File.Move(temp, path);
        }
        finally { File.Delete(temp); }
        return name;
    }

    private async Task<bool> CopyScreenshot(CancellationToken cancel)
    {
        var file = _shot.File;
        if (file == null || !File.Exists(Path.Combine(ShotFolder, file))) throw new DataError("shot.gone");
        using var stream = File.OpenRead(Path.Combine(ShotFolder, file));
        var bitmap = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        bitmap.Freeze();
        try
        {
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(
                () => System.Windows.Clipboard.SetImage(bitmap), System.Windows.Threading.DispatcherPriority.Normal, cancel);
            return true;
        }
        catch (System.Runtime.InteropServices.ExternalException) { throw new DataError("shot.clipboard"); }
    }
}
