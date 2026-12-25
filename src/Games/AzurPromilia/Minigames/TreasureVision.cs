using Apap.Core;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Minigames;

public sealed class TreasureVision : IDisposable
{
    public sealed record TreasureRead(bool Visible, PixelRect? Icon, PixelRect? Key,
        List<MinigameBand> Bands, double[] Presence);
    private readonly Mat _icon;
    private readonly Mat _key;
    private readonly int _roiX = (int)Math.Round(0.6797 * 1920), _roiY = (int)Math.Round(0.2324 * 1080);
    private readonly int _roiW = (int)Math.Round((0.7021 - 0.6797) * 1920), _roiH = (int)Math.Round((0.7778 - 0.2324) * 1080);
    private readonly int _keyX = (int)Math.Round(0.630 * 1920), _keyY = (int)Math.Round(0.200 * 1080);
    private readonly int _keyW = (int)Math.Round((0.700 - 0.630) * 1920), _keyH = (int)Math.Round((0.820 - 0.200) * 1080);

    public TreasureVision(string assetDirectory)
    {
        string icon = Path.Combine(assetDirectory, "treasure_icon.png");
        string key = Path.Combine(assetDirectory, "treasure_key_icon.png");
        _icon = Cv2.ImRead(icon, ImreadModes.Grayscale);
        _key = Cv2.ImRead(key, ImreadModes.Grayscale);
        if (_icon.Empty() || _key.Empty()) throw new DataError("minigame.templatesMissing");
    }

    public bool Visible(Frame frame)
    {
        using var bgr = MinigameVision.Bgr(frame);
        using var normalized = MinigameVision.Normalize(bgr, 1920, 1080);
        return FindIcon(normalized) != null && FindKey(normalized) != null && FindBands(normalized).Count > 0;
    }

    public TreasureRead Read(Frame frame)
    {
        using var bgr = MinigameVision.Bgr(frame);
        using var normalized = MinigameVision.Normalize(bgr, 1920, 1080);
        var icon = FindIcon(normalized);
        var key = FindKey(normalized);
        var bands = FindBands(normalized);
        var presence = bands.Select(b => Presence(normalized, b)).ToArray();
        return new TreasureRead(icon != null && key != null && bands.Count > 0, icon, key, bands, presence);
    }

    public bool IsVisible(Mat normalized) => FindIcon(normalized) != null;
    public PixelRect? Icon(Mat normalized) => FindIcon(normalized);
    public PixelRect? Key(Mat normalized) => FindKey(normalized);
    public List<MinigameBand> Bands(Mat normalized) => FindBands(normalized);

    public double Presence(Mat normalized, MinigameBand band)
    {
        var rect = new Rect(Math.Clamp(band.X, 0, normalized.Width - 1), Math.Clamp(band.Y, 0, normalized.Height - 1),
            Math.Max(0, Math.Min(band.Width, normalized.Width - band.X)), Math.Max(0, Math.Min(band.Height, normalized.Height - band.Y)));
        if (rect.Width <= 0 || rect.Height <= 0) return 0;
        using var crop = new Mat(normalized, rect);
        using var hsv = new Mat(); Cv2.CvtColor(crop, hsv, ColorConversionCodes.BGR2HSV);
        using var mask = new Mat(); Cv2.InRange(hsv, new Scalar(0, 0, 190), new Scalar(180, 80, 255), mask);
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        Cv2.MorphologyEx(mask, mask, MorphTypes.Open, kernel);
        return Cv2.CountNonZero(mask) / (double)(rect.Width * rect.Height);
    }

    private PixelRect? FindIcon(Mat bgr)
    {
        using var gray = new Mat();
        Cv2.CvtColor(bgr, gray, ColorConversionCodes.BGR2GRAY);
        return MatchCenter(gray, _icon, new Rect(0, 0, gray.Width, gray.Height), 0.60);
    }

    private PixelRect? FindKey(Mat bgr)
    {
        using var gray = new Mat();
        Cv2.CvtColor(bgr, gray, ColorConversionCodes.BGR2GRAY);
        return MatchCenter(gray, _key, new Rect(_keyX, _keyY, _keyW, _keyH), 0.60);
    }

    private static PixelRect? MatchCenter(Mat gray, Mat template, Rect region, double threshold)
    {
        using var crop = new Mat(gray, region);
        using var scores = new Mat();
        Cv2.MatchTemplate(crop, template, scores, TemplateMatchModes.CCoeffNormed);
        Cv2.MinMaxLoc(scores, out _, out double score, out _, out Point at);
        return score >= threshold ? new PixelRect(region.X + at.X, region.Y + at.Y, template.Width, template.Height) : null;
    }

    private List<MinigameBand> FindBands(Mat bgr)
    {
        using var roi = new Mat(bgr, new Rect(_roiX, _roiY, _roiW, _roiH));
        using var hsv = new Mat(); Cv2.CvtColor(roi, hsv, ColorConversionCodes.BGR2HSV);
        using var mask = new Mat(); Cv2.InRange(hsv, new Scalar(0, 0, 190), new Scalar(180, 80, 255), mask);
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        Cv2.MorphologyEx(mask, mask, MorphTypes.Open, kernel);
        using var labels = new Mat(); using var stats = new Mat(); using var centres = new Mat();
        int count = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centres, PixelConnectivity.Connectivity4);
        var result = new List<MinigameBand>();
        for (int i = 1; i < count; i++)
        {
            int x = stats.At<int>(i, 0), y = stats.At<int>(i, 1), w = stats.At<int>(i, 2), h = stats.At<int>(i, 3), area = stats.At<int>(i, 4);
            if (area < 300 || w > 30 || h < 30 || h / (double)Math.Max(w, 1) < 2.0) continue;
            if (x <= 1 || x + w >= _roiW - 1) continue;
            result.Add(new MinigameBand(_roiX + x, _roiY + y, w, h));
        }
        return result.OrderBy(b => b.Y).ToList();
    }

    public void Dispose()
    {
        _icon.Dispose(); _key.Dispose();
    }
}
