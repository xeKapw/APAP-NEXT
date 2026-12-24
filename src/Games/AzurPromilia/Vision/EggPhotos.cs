using Apap.Core;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Vision;

public sealed record EggPhoto(string? EggName, string? Image);

// Real reward crops only. Old receipts predate the name field. Load one reader for the
// batch if needed and release it before returning to the history page.
public sealed class EggPhotos(string content, string locale, string modelRoot) : IDisposable
{
    private LineReader? _reader;
    private EggWords? _words;

    public EggPhoto Read(byte[] jpeg, string? name, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            using var color = Cv2.ImDecode(jpeg, ImreadModes.Color);
            if (color.Empty() || color.Width < 20 || color.Height < 20) return new(name, null);
            // A side notification is a line of text. Only a central card shows the egg.
            bool card = (double)color.Width / color.Height is >= .94 and <= 1.10;
            if (string.IsNullOrWhiteSpace(name))
            {
                if (_words == null)
                {
                    _words = EggWords.Load(content, locale);
                    using var rules = ScreenRules.Load(Path.Combine(content, "visual"), locale, loadPatterns: false);
                    _reader = LineReader.Open(modelRoot, rules, Path.Combine(content, "models"));
                }
                if (_reader != null)
                {
                    using var pixels = new Mat();
                    Cv2.CvtColor(color, pixels, ColorConversionCodes.BGR2BGRA);
                    var area = new PixelRect(0, 0, pixels.Width, pixels.Height);
                    if (_words.Match(_reader.Read(pixels, area, token) ?? [], area, !card) is { } line)
                        name = _words.Name(line);
                }
            }
            if (!card) return new(name, null);
            int size = (int)Math.Round(.48 * color.Width);
            using var crop = new Mat(color, new Rect((int)(.513 * color.Width) - size / 2,
                (int)(.31 * color.Height) - size / 2, size, size));
            using var thumb = new Mat();
            Cv2.Resize(crop, thumb, new Size(96, 96), interpolation: InterpolationFlags.Area);
            var bytes = thumb.ToBytes(".jpg", [new ImageEncodingParam(ImwriteFlags.JpegQuality, 90)]);
            return new(name, "data:image/jpeg;base64," + Convert.ToBase64String(bytes));
        }
        catch (Exception ex) when (ex is OpenCVException or ArgumentException)
        {
            return new(name, null);
        }
    }

    public void Dispose() => _reader?.Dispose();
}
