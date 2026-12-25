using Apap.Core;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Minigames;

public sealed class JengaVision : IDisposable
{
    private readonly List<(Mat Detail, string Kind)> _templates = [];
    private readonly List<Mat> _birds = [];
    private readonly List<(string Name, Mat Detail)> _results = [];
    private readonly List<Mat> _owned = [];
    private readonly Mat? _controls, _controlsRight, _divider;

    public JengaVision(string assetDirectory)
    {
        IEnumerable<string> files = Directory.Exists(assetDirectory)
            ? Directory.EnumerateFiles(assetDirectory, "*.png").OrderBy(p => p, StringComparer.Ordinal)
            : Enumerable.Empty<string>();
        foreach (string path in files)
        {
            string stem = Path.GetFileNameWithoutExtension(path);
            using var gray = Cv2.ImRead(path, ImreadModes.Grayscale);
            if (gray.Empty()) continue;
            if (stem.StartsWith("bird", StringComparison.Ordinal))
            {
                using var small = new Mat(); Cv2.Resize(gray, small, new Size(Math.Max(1, gray.Width / 2), Math.Max(1, gray.Height / 2)));
                var detail = MinigameVision.Detail(small, 3); _owned.Add(detail); _birds.Add(detail);
            }
            else if (stem == "controls") _controls = gray.Clone();
            else if (stem == "controls_right") _controlsRight = gray.Clone();
            else if (stem == "counter_divider") _divider = gray.Clone();
            else if (stem is "score" or "README") continue;
            else
            {
                using var small = new Mat(); Cv2.Resize(gray, small, new Size(Math.Max(1, gray.Width / 2), Math.Max(1, gray.Height / 2)));
                var detail = MinigameVision.Detail(small, 3);
                string kind = stem.StartsWith("rabbit", StringComparison.Ordinal) ? "rabbit" :
                    stem.StartsWith("owl", StringComparison.Ordinal) ? "owl" : stem.StartsWith("stone", StringComparison.Ordinal) ? "monkey" : "";
                _owned.Add(detail); _templates.Add((detail, kind));
            }
        }
        string results = Path.Combine(assetDirectory, "results");
        IEnumerable<string> resultFiles = Directory.Exists(results)
            ? Directory.EnumerateFiles(results, "*.png").OrderBy(p => p, StringComparer.Ordinal)
            : Enumerable.Empty<string>();
        foreach (string path in resultFiles)
        {
            using var gray = Cv2.ImRead(path, ImreadModes.Grayscale);
            if (gray.Empty()) continue;
            using var small = new Mat(); Cv2.Resize(gray, small, new Size(Math.Max(1, gray.Width / 2), Math.Max(1, gray.Height / 2)));
            var detail = MinigameVision.Detail(small, 3); _owned.Add(detail);
            _results.Add((Path.GetFileNameWithoutExtension(path).Split('_')[0], detail));
        }
    }

    public bool IsActive(Frame frame)
    {
        using var bgr = MinigameVision.Bgr(frame);
        using var normalized = MinigameVision.Normalize(bgr, 1920, 1080);
        return IsActive(normalized);
    }

    public bool IsActive(Mat bgr)
    {
        if (!HasStar(bgr, 932, 1012, 48, 138)) return false;
        using var gray = new Mat(); Cv2.CvtColor(bgr, gray, ColorConversionCodes.BGR2GRAY);
        if (_divider != null)
        {
            using var crop = new Mat(gray, new Rect(1777, 98, 40, 70));
            if (MinigameVision.MatchMax(crop, _divider) >= 0.93) return true;
        }
        if (_controlsRight != null)
        {
            using var crop = new Mat(gray, new Rect(1780, 726, 132, 56));
            if (MinigameVision.MatchMax(crop, _controlsRight) >= 0.75) return true;
        }
        if (_controls != null)
        {
            using var crop = new Mat(gray, new Rect(826, 48, 94, 44));
            if (MinigameVision.MatchMax(crop, _controls) >= 0.75 && HasStar(bgr, 932, 1012, 1550, 1640)) return true;
        }
        return false;
    }

    private static bool HasStar(Mat bgr, int y1, int y2, int x1, int x2)
    {
        using var hsv = new Mat(); Cv2.CvtColor(bgr, hsv, ColorConversionCodes.BGR2HSV);
        using var roi = new Mat(hsv, new Rect(x1, y1, x2 - x1, y2 - y1));
        using var gold = new Mat(); using var white = new Mat();
        Cv2.InRange(roi, new Scalar(15, 100, 180), new Scalar(40, 255, 255), gold);
        Cv2.InRange(roi, new Scalar(0, 0, 220), new Scalar(179, 80, 255), white);
        return Cv2.CountNonZero(gold) / (double)gold.Total() > 0.20 && Cv2.CountNonZero(white) / (double)white.Total() > 0.025;
    }

    public JengaObservation? Detect(Frame frame)
    {
        using var bgr = MinigameVision.Bgr(frame);
        using var normalized = MinigameVision.Normalize(bgr, 1920, 1080);
        return Detect(normalized);
    }

    public JengaObservation? Detect(Mat bgr)
    {
        using var gray = new Mat(); Cv2.CvtColor(bgr, gray, ColorConversionCodes.BGR2GRAY);
        using var small = new Mat(); Cv2.Resize(gray, small, new Size(960, 540));
        using var detail = MinigameVision.Detail(small, 3);
        var birds = FindBirds(detail);
        if (birds.Count == 0) return null;
        JengaPiece? bestBird = null, bestCarried = null, bestTower = null;
        double bestCarriedScore = 0, bestTowerScore = 0;
        foreach (var bird in birds)
        {
            var (x1, y1, x2, y2) = (Math.Max(520, bird.X - 100), Math.Max(90, bird.Bottom - 15),
                Math.Min(1440, bird.X + 100), Math.Min(650, bird.Bottom + 270));
            var carried = MatchBest(detail, _templates, x1 / 2d, y1 / 2d, x2 / 2d, y2 / 2d, 0.50, out double carriedScore);
            if (carried == null || Math.Abs(carried.X - bird.X) >= 28) continue;
            if (carried.Top - bird.Bottom < -12 || carried.Top - bird.Bottom > 100) continue;
            if (carriedScore > bestCarriedScore)
            {
                bestCarriedScore = carriedScore; bestCarried = carried; bestBird = bird;
            }
        }
        if (bestCarried == null || bestBird == null) return null;
        bestTower = MatchBest(detail, _templates, 50, 285, 910, 530, 0.40, out bestTowerScore);
        if (bestTower == null || bestTower.Top - bestCarried.Bottom <= 100) return null;
        return new JengaObservation(bestCarried, bestTower, bestBird);
    }

    private List<JengaPiece> FindBirds(Mat detail)
    {
        var birds = new List<JengaPiece>();
        var (x, y, w, h) = (260, 0, 460, 225);
        var best = MatchBest(detail, _birds.Select(t => (t, "")).ToList(), x, y, x + w, y + h, 0.60, out double score);
        if (best != null) birds.Add(best);
        return birds;
    }

    private static JengaPiece? MatchBest(Mat detail, IReadOnlyList<(Mat Detail, string Kind)> templates,
        double x1, double y1, double x2, double y2, double threshold, out double bestScore)
    {
        bestScore = -1; JengaPiece? best = null;
        int left = Math.Clamp((int)Math.Round(x1), 0, detail.Width - 1), top = Math.Clamp((int)Math.Round(y1), 0, detail.Height - 1);
        int right = Math.Clamp((int)Math.Round(x2), left + 1, detail.Width), bottom = Math.Clamp((int)Math.Round(y2), top + 1, detail.Height);
        if (right - left < 2 || bottom - top < 2) return null;
        using var roi = new Mat(detail, new Rect(left, top, right - left, bottom - top));
        foreach (var (template, kind) in templates)
        {
            if (template.Width >= roi.Width || template.Height >= roi.Height) continue;
            using var scores = new Mat();
            Cv2.MatchTemplate(roi, template, scores, TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(scores, out _, out double score, out _, out Point at);
            if (score <= bestScore || score < threshold) continue;
            bestScore = score;
            best = new JengaPiece((left + at.X + template.Width / 2d) * 2,
                (top + at.Y) * 2d, (top + at.Y + template.Height) * 2d,
                template.Width * 2d, score, kind);
        }
        return best;
    }

    public string? PlacementResult(Frame frame)
    {
        using var bgr = MinigameVision.Bgr(frame);
        using var normalized = MinigameVision.Normalize(bgr, 1920, 1080);
        using var gray = new Mat(); Cv2.CvtColor(normalized, gray, ColorConversionCodes.BGR2GRAY);
        using var crop = new Mat(gray, new Rect(250, 250, 1000, 670));
        using var small = new Mat(); Cv2.Resize(crop, small, new Size(500, 335));
        using var detail = MinigameVision.Detail(small, 3);
        string? bestName = null; double best = -1, runner = -1;
        foreach (var (name, template) in _results)
        {
            double score = MinigameVision.MatchMax(detail, template);
            if (score > best) { runner = best; best = score; bestName = name; }
            else runner = Math.Max(runner, score);
        }
        return best >= 0.60 && best - runner >= 0.20 ? bestName : null;
    }

    public void Dispose()
    {
        foreach (var mat in _owned) mat.Dispose();
        _controls?.Dispose(); _controlsRight?.Dispose(); _divider?.Dispose();
    }
}
