using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Apap.Core;
using global::Windows.Graphics.Imaging;
using global::Windows.Media.Ocr;

namespace Apap.Windows;

public sealed partial class GameDevice
{
    private static readonly ConcurrentDictionary<string, OcrEngine> Engines = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Read only the supplied pixels. This method neither binds a window nor starts device threads.</summary>
    public static async ValueTask<IReadOnlyList<TextHit>> ReadTextAsync(
        Frame frame, PixelRect region, string locale, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var crop = region.Intersect(new(0, 0, frame.Width, frame.Height));
        if (crop.Width == 0 || crop.Height == 0 || string.IsNullOrWhiteSpace(locale)) return [];
        try
        {
            if (!Engines.TryGetValue(locale, out var engine))
            {
                engine = OcrResources.CreateEngine(locale);
                if (engine is null) return [];
                Engines[locale] = engine;
            }

            int limit = (int)OcrEngine.MaxImageDimension;
            if (crop.Width > limit || crop.Height > limit) return [];
            using var input = CopyRegion(frame, crop);
            var result = await engine.RecognizeAsync(input).AsTask(token).ConfigureAwait(false);
            var hits = new List<TextHit>(result.Lines.Count);
            foreach (var line in result.Lines)
            {
                if (line.Words.Count == 0) continue;
                double x0 = crop.Width, y0 = crop.Height, x1 = 0, y1 = 0;
                foreach (var word in line.Words)
                {
                    var bounds = word.BoundingRect;
                    x0 = Math.Min(x0, bounds.Left);
                    y0 = Math.Min(y0, bounds.Top);
                    x1 = Math.Max(x1, bounds.Right);
                    y1 = Math.Max(y1, bounds.Bottom);
                }
                var rect = new PixelRect(crop.X + (int)x0, crop.Y + (int)y0,
                    (int)Math.Ceiling(x1) - (int)x0, (int)Math.Ceiling(y1) - (int)y0);
                hits.Add(new TextHit(line.Text, rect.Intersect(crop)));
            }
            return hits;
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or NotSupportedException
            or UnauthorizedAccessException or FileNotFoundException or InvalidOperationException)
        {
            // This recognizer is optional. No image or recognized text leaves memory.
            token.ThrowIfCancellationRequested();
            return [];
        }
    }

    private static SoftwareBitmap CopyRegion(Frame frame, PixelRect crop)
    {
        int bytes = checked(crop.Width * 4);
        int size = checked(bytes * crop.Height);
        if (bytes == frame.Stride)
        {
            return SoftwareBitmap.CreateCopyFromBuffer(frame.Pixels.AsBuffer(crop.Y * frame.Stride, size),
                BitmapPixelFormat.Bgra8, crop.Width, crop.Height, BitmapAlphaMode.Ignore);
        }
        byte[] buffer = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            for (int y = 0; y < crop.Height; y++)
                Buffer.BlockCopy(frame.Pixels, (crop.Y + y) * frame.Stride + crop.X * 4, buffer, y * bytes, bytes);
            return SoftwareBitmap.CreateCopyFromBuffer(buffer.AsBuffer(0, size),
                BitmapPixelFormat.Bgra8, crop.Width, crop.Height, BitmapAlphaMode.Ignore);
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }
}
