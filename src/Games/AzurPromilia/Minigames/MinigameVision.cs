using Apap.Core;
using Apap.Games.AzurPromilia.Vision;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Minigames;

public readonly record struct MinigamePoint(double X, double Y);

public readonly record struct MinigameBand(int X, int Y, int Width, int Height)
{
    public int CenterY => Y + Height / 2;
    public Pixel Center => new(X + Width / 2, Y + Height / 2);
}

public sealed record RhythmNote(string Color, double Head, double Tail, double Y, bool Long)
{
    public bool Blue => Color == "blue";
    public bool Red => Color == "red";
    public bool Purple => Color == "purple";
}

public sealed record JengaPiece(double X, double Top, double Bottom, double Width, double Confidence = 1, string Kind = "");
public sealed record JengaObservation(JengaPiece Carried, JengaPiece Tower, JengaPiece? Bird = null);

/// <summary>Shared image helpers and template lookup for the four automatic minigames.</summary>
public sealed class MinigameVision : IDisposable
{
    private readonly string _root;

    public MinigameVision(string visualRoot, string locale = "zh-CN")
    {
        _root = Path.Combine(visualRoot, "common", "minigames");
        Kibo = new KiboPairVision(Path.Combine(_root, "kibo_pair"));
        Rhythm = new RhythmVision();
        Treasure = new TreasureVision(Path.Combine(_root, "treasure"));
        Jenga = new JengaVision(Path.Combine(_root, "jenga"));
        KiboText = KiboTextRules.Load(visualRoot, locale);
    }

    public KiboPairVision Kibo { get; }
    public RhythmVision Rhythm { get; }
    public TreasureVision Treasure { get; }
    public JengaVision Jenga { get; }
    public KiboTextRules? KiboText { get; }

    public void Dispose()
    {
        Kibo.Dispose();
        Jenga.Dispose();
        Treasure.Dispose();
        Rhythm.Dispose();
    }

    internal static Mat Bgr(Frame frame)
    {
        using var view = frame.View();
        var bgr = new Mat();
        Cv2.CvtColor(view, bgr, ColorConversionCodes.BGRA2BGR);
        return bgr;
    }

    internal static Mat Normalize(Mat bgr, int width, int height)
    {
        if (bgr.Width == width && bgr.Height == height) return bgr.Clone();
        var result = new Mat();
        Cv2.Resize(bgr, result, new Size(width, height), 0, 0, InterpolationFlags.Area);
        return result;
    }

    internal static Mat Detail(Mat gray, double sigma)
    {
        var source = new Mat();
        gray.ConvertTo(source, MatType.CV_32F);
        using var blur = new Mat();
        Cv2.GaussianBlur(source, blur, new Size(0, 0), sigma);
        Cv2.Subtract(source, blur, source);
        Cv2.Min(source, Scalar.All(40), source);
        Cv2.Max(source, Scalar.All(-40), source);
        return source;
    }

    internal static double MatchMax(Mat image, Mat template)
    {
        if (image.Width < template.Width || image.Height < template.Height) return -1;
        using var scores = new Mat();
        Cv2.MatchTemplate(image, template, scores, TemplateMatchModes.CCoeffNormed);
        Cv2.MinMaxLoc(scores, out _, out double high, out _, out _);
        return double.IsFinite(high) ? high : -1;
    }
}
