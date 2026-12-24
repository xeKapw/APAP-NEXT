using Apap.Core;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Minigames;

/// <summary>
/// 祖赞卡之梯视觉观测（ok-ap-main JengaDetector 的逐函数移植）。全部输出使用 1920×1080 坐标，不发送输入。
/// 灰度高通模板消除昼夜光照与模糊背景的干扰；鸟用于确认悬挂状态，图腾模板用于定位真实承接面；
/// 新造型可从鸟下方的清晰轮廓学习。会话状态全部保存在实例字段，由 ResetTracking 管理。
/// </summary>
public sealed class JengaVision : IDisposable
{
    private sealed class Template(Mat detail, string kind)
    {
        public Mat Detail { get; } = detail;
        public string Kind { get; } = kind;
    }

    private readonly List<Mat> _owned = [];
    private readonly List<Template> _templates = [];
    private readonly List<Template> _birdTemplates = [];
    private readonly List<List<Template>> _learned = [];
    private readonly Dictionary<string, List<Mat>> _results = [];
    private readonly Mat? _controls, _controlsRight, _controlsRightMask, _counterDivider, _score;

    private double? _pixelsPerUnit;
    private Mat? _heldTemplate;
    private double? _heldFullHeight, _heldFullWidth, _heldFaceOffset;
    private readonly List<JengaPiece> _heldShapeSamples = [];
    private Mat? _towerTemplate;
    private double? _towerFullHeight;
    private JengaPiece? _towerLast;
    private string _heldKind = "", _towerKind = "";
    private int _identityRetry, _identityVotes, _identityStrongVotes;
    private string _identityCandidate = "";
    private (double Min, double Max)? _identityExtent;
    private Mat? _identityPixels;

    /// <summary>上一轮观测到的世界到像素比例；由玩家拟合出的轨道振幅写入。null 表示未校准。</summary>
    public double? PixelsPerUnit { get => _pixelsPerUnit; set => _pixelsPerUnit = value; }

    public JengaVision(string assetDirectory)
    {
        IEnumerable<string> files = Directory.Exists(assetDirectory)
            ? Directory.EnumerateFiles(assetDirectory, "*.png").OrderBy(p => p, StringComparer.Ordinal)
            : [];
        foreach (string path in files)
        {
            string stem = Path.GetFileNameWithoutExtension(path);
            using var gray = Cv2.ImRead(path, ImreadModes.Grayscale);
            if (gray.Empty()) continue;
            if (stem.StartsWith("bird", StringComparison.Ordinal))
            {
                using var small = Resize(gray, 0.5, 0.5);
                var detail = Highpass(small);
                _owned.Add(detail);
                _birdTemplates.Add(new Template(detail, ""));
            }
            else if (stem == "controls") _controls = Own(gray.Clone());
            else if (stem == "controls_right")
            {
                using var raw = Cv2.ImRead(path, ImreadModes.Unchanged);
                if (!raw.Empty() && raw.Channels() == 4)
                {
                    var right = new Mat();
                    Cv2.CvtColor(raw, right, ColorConversionCodes.BGRA2GRAY);
                    var mask = new Mat();
                    Cv2.ExtractChannel(raw, mask, 3);
                    _controlsRight = Own(right);
                    _controlsRightMask = Own(mask);
                }
                else _controlsRight = Own(gray.Clone());
            }
            else if (stem == "counter_divider") _counterDivider = Own(gray.Clone());
            else if (stem == "score") _score = Own(gray.Clone());
            else
            {
                string kind = stem.StartsWith("rabbit", StringComparison.Ordinal) ? "rabbit" :
                    stem.StartsWith("owl", StringComparison.Ordinal) ? "owl" :
                    stem.StartsWith("stone", StringComparison.Ordinal) ? "monkey" : "";
                foreach (Mat variant in Variants(gray))
                {
                    _owned.Add(variant);
                    _templates.Add(new Template(variant, kind));
                }
            }
        }
        string results = Path.Combine(assetDirectory, "results");
        if (Directory.Exists(results))
        {
            foreach (string path in Directory.EnumerateFiles(results, "*.png").OrderBy(p => p, StringComparer.Ordinal))
            {
                using var gray = Cv2.ImRead(path, ImreadModes.Grayscale);
                if (gray.Empty()) continue;
                string name = Path.GetFileNameWithoutExtension(path).Split('_', 2)[0];
                if (!_results.TryGetValue(name, out var group)) _results[name] = group = [];
                foreach (double scale in new[] { 0.8, 0.9, 1.0, 1.1, 1.2 })
                {
                    using var small = Resize(gray, scale / 2, scale / 2);
                    var detail = Highpass(small);
                    _owned.Add(detail);
                    group.Add(detail);
                }
            }
        }
    }

    private Mat Own(Mat value) { _owned.Add(value); return value; }

    // Python cv2.resize(gray, None, fx, fy) 的默认双线性插值；v 为 0.5*scale 等固定倍率。
    private static Mat Resize(Mat src, double fx, double fy,
        InterpolationFlags interpolation = InterpolationFlags.Linear)
    {
        var dst = new Mat();
        Cv2.Resize(src, dst, new Size(Math.Max(1, (int)Math.Round(src.Width * fx)),
            Math.Max(1, (int)Math.Round(src.Height * fy))), 0, 0, interpolation);
        return dst;
    }

    private static Mat ResizeTo(Mat src, int width, int height)
    {
        var dst = new Mat();
        Cv2.Resize(src, dst, new Size(width, height));
        return dst;
    }

    // _detail(gray)：cv2.GaussianBlur(gray,(0,0),3) 后裁剪到 ±15；原算法依赖这一裁剪，不能用共享的 ±40 版本。
    private static Mat Highpass(Mat gray)
    {
        var detail = new Mat();
        gray.ConvertTo(detail, MatType.CV_32F);
        using var blur = new Mat();
        Cv2.GaussianBlur(detail, blur, new Size(0, 0), 3);
        Cv2.Subtract(detail, blur, detail);
        Cv2.Min(detail, Scalar.All(15), detail);
        Cv2.Max(detail, Scalar.All(-15), detail);
        return detail;
    }

    private static Mat Rotate(Mat src, double angle)
    {
        using var matrix = Cv2.GetRotationMatrix2D(new Point2f(src.Width / 2f, src.Height / 2f), angle, 1);
        var dst = new Mat();
        Cv2.WarpAffine(src, dst, matrix, new Size(src.Width, src.Height),
            InterpolationFlags.Linear, BorderTypes.Reflect);
        return dst;
    }

    // _variants(gray)：0.9/1.0/1.1 尺度 × -8/0/8 度的半分辨率灰度高通模板。
    private static List<Mat> Variants(Mat gray)
    {
        var variants = new List<Mat>();
        foreach (double scale in new[] { 0.9, 1.0, 1.1 })
        {
            using var small = Resize(gray, 0.5 * scale, 0.5 * scale);
            foreach (double angle in new[] { -8.0, 0.0, 8.0 })
            {
                using var rotated = Rotate(small, angle);
                variants.Add(Highpass(rotated));
            }
        }
        return variants;
    }

    // normalize(frame)：仅接受 ≥120 像素、宽高比 16:9（±0.04）的 BGR 画面，统一缩放到 1920×1080。
    private static Mat? Normalize(Mat bgr)
    {
        if (bgr.Empty() || bgr.Channels() < 3 || Math.Min(bgr.Width, bgr.Height) < 120) return null;
        if (Math.Abs(bgr.Width / (double)bgr.Height - 16.0 / 9.0) > 0.04) return null;
        return bgr.Width == 1920 && bgr.Height == 1080 ? bgr.Clone() : ResizeTo(bgr, 1920, 1080);
    }

    // _has_star：金色星与白色高光同时达到面板占比。
    private static bool HasStar(Mat frame, int y1, int y2, int x1, int x2)
    {
        using var hsv = new Mat();
        Cv2.CvtColor(frame, hsv, ColorConversionCodes.BGR2HSV);
        using var crop = new Mat(hsv, new Rect(x1, y1, x2 - x1, y2 - y1));
        using var gold = new Mat();
        using var white = new Mat();
        Cv2.InRange(crop, new Scalar(15, 100, 180), new Scalar(40, 255, 255), gold);
        Cv2.InRange(crop, new Scalar(0, 0, 220), new Scalar(179, 80, 255), white);
        double total = gold.Total();
        return Cv2.CountNonZero(gold) / total > 0.20 && Cv2.CountNonZero(white) / total > 0.025;
    }

    // _match_hud：匹配结果里的非有限值被过滤，只剩 NaN/-inf 时返回 -1。
    private static double MatchHud(Mat grayRoi, Mat template, Mat? mask = null)
    {
        if (grayRoi.Empty() || template.Empty() || template.Width > grayRoi.Width || template.Height > grayRoi.Height)
            return -1;
        using var scores = new Mat();
        if (mask != null) Cv2.MatchTemplate(grayRoi, template, scores, TemplateMatchModes.CCoeffNormed, mask);
        else Cv2.MatchTemplate(grayRoi, template, scores, TemplateMatchModes.CCoeffNormed);
        scores.GetArray(out float[] data);
        double best = double.NegativeInfinity;
        foreach (float value in data)
            if (float.IsFinite(value) && value > best) best = value;
        return double.IsFinite(best) ? best : -1.0;
    }

    // is_active：左下星 + 计数翻牌分隔线，或星 + 右下按键提示；兼容旧版顶部按键提示 + 右下星。
    public bool IsActive(Frame frame)
    {
        using var bgr = MinigameVision.Bgr(frame);
        return IsActive(bgr);
    }

    public bool IsActive(Mat bgr)
    {
        using var frame = Normalize(bgr);
        if (frame == null) return false;
        if (HasStar(frame, 932, 1012, 48, 138))
        {
            // 重试时可能隐藏按键提示。计数翻牌会扫过斜线左侧，右侧与边框保持可见。
            if (_counterDivider != null)
            {
                using var gray = new Mat();
                using var crop = new Mat(frame, new Rect(1777, 98, 40, 70));
                Cv2.CvtColor(crop, gray, ColorConversionCodes.BGR2GRAY);
                if (MatchHud(gray, _counterDivider) >= 0.93) return true;
            }
            // 按键图标随本地化提示的排版横移。
            if (_controlsRight != null)
            {
                using var gray = new Mat();
                using var crop = new Mat(frame, new Rect(1780, 726, 132, 56));
                Cv2.CvtColor(crop, gray, ColorConversionCodes.BGR2GRAY);
                if (MatchHud(gray, _controlsRight, _controlsRightMask) >= 0.75) return true;
            }
        }
        // 兼容旧版 HUD：顶部按键提示（鼠标 / F）+ 右下星星
        if (_controls != null)
        {
            using var gray = new Mat();
            using var crop = new Mat(frame, new Rect(826, 48, 94, 44));
            Cv2.CvtColor(crop, gray, ColorConversionCodes.BGR2GRAY);
            if (MatchHud(gray, _controls) >= 0.75 && HasStar(frame, 932, 1012, 1550, 1640)) return true;
        }
        return false;
    }

    // _matches：factor=4 时在粗一层的金字塔重捕获（INTER_AREA），否则使用半分辨率细节图。
    // 每个模板最多保留 3 个竖直堆叠的峰值，再按同类空间重叠去重；学习裁剪只继承强且位置一致的已知类别。
    private List<JengaPiece> Matches(Mat detail, IReadOnlyList<Template> templates,
        (double X1, double Y1, double X2, double Y2) bounds, double threshold, string? kind = null)
    {
        int factor = templates.Count > 8 ? 4 : 2;
        Mat search = detail;
        Mat? shrunk = null;
        try
        {
            if (factor == 4)
            {
                shrunk = Resize(detail, 0.5, 0.5, InterpolationFlags.Area);
                search = shrunk;
            }
            int x1 = (int)Math.Round(bounds.X1 / factor), y1 = (int)Math.Round(bounds.Y1 / factor);
            int x2 = (int)Math.Round(bounds.X2 / factor), y2 = (int)Math.Round(bounds.Y2 / factor);
            x1 = Math.Clamp(x1, 0, search.Width); x2 = Math.Clamp(x2, 0, search.Width);
            y1 = Math.Clamp(y1, 0, search.Height); y2 = Math.Clamp(y2, 0, search.Height);
            if (x2 <= x1 || y2 <= y1) return [];
            using var roi = new Mat(search, new Rect(x1, y1, x2 - x1, y2 - y1));
            var matches = new List<JengaPiece>();
            foreach (Template template in templates)
            {
                string matchedKind = kind ?? template.Kind;
                Mat pattern = template.Detail;
                Mat? reduced = null;
                try
                {
                    if (factor == 4)
                    {
                        reduced = Resize(pattern, 0.5, 0.5, InterpolationFlags.Area);
                        pattern = reduced;
                    }
                    int h = pattern.Height, w = pattern.Width;
                    if (h >= roi.Height || w >= roi.Width) continue;
                    using var scores = new Mat();
                    Cv2.MatchTemplate(roi, pattern, scores, TemplateMatchModes.CCoeffNormed);
                    for (int peak = 0; peak < 3; peak++)
                    {
                        Cv2.MinMaxLoc(scores, out _, out double score, out _, out Point at);
                        if (score < threshold) break;
                        matches.Add(new JengaPiece(
                            (x1 + at.X + w / 2.0) * factor,
                            (y1 + at.Y) * factor,
                            (y1 + at.Y + h) * factor,
                            w * factor, score, matchedKind));
                        int ys = Math.Max(0, at.Y - h / 2), ye = Math.Min(scores.Rows, at.Y + h / 2);
                        int xs = Math.Max(0, at.X - w / 2), xe = Math.Min(scores.Cols, at.X + w / 2);
                        if (ye > ys && xe > xs)
                        {
                            using var skipped = new Mat(scores, new Rect(xs, ys, xe - xs, ye - ys));
                            skipped.SetTo(Scalar.All(0));
                        }
                    }
                }
                finally { reduced?.Dispose(); }
            }
            var unique = new List<JengaPiece>();
            foreach (JengaPiece item in matches.OrderByDescending(p => p.Confidence))
            {
                JengaPiece piece = item;
                if (piece.Kind.Length == 0)
                {
                    // 学习会话裁剪可能比参考模板相关更高，但仍描绘同一已知雕塑：只继承强且空间一致的类别，保留学习边界。
                    JengaPiece? known = null;
                    foreach (JengaPiece candidate in matches)
                    {
                        if (candidate.Kind.Length == 0 || candidate.Confidence < 0.72 ||
                            Math.Abs(candidate.X - item.X) > 16 || Math.Abs(candidate.Top - item.Top) > 35 ||
                            Math.Abs(candidate.Bottom - item.Bottom) > 35) continue;
                        if (known == null || candidate.Confidence > known.Confidence) known = candidate;
                    }
                    if (known != null) piece = piece with { Kind = known.Kind };
                }
                if (!unique.Any(p => Math.Abs(piece.X - p.X) < 45 && Math.Abs(piece.Top - p.Top) < 80))
                    unique.Add(piece);
            }
            return unique;
        }
        finally { shrunk?.Dispose(); }
    }

    // _carried_below：用鸟正下方的雕塑验证鸟候选；学习过的模板与参考模板之间按原阈值回退。
    private (JengaPiece? Carried, (double X1, double Y1, double X2, double Y2) Bounds) CarriedBelow(
        Mat frame, Mat detail, JengaPiece bird, IReadOnlyList<Template> templates)
    {
        var bounds = (X1: Math.Max(520, bird.X - 100), Y1: Math.Max(90, bird.Bottom - 15),
            X2: Math.Min(1440, bird.X + 100), Y2: Math.Min(650, bird.Bottom + 270));
        List<JengaPiece> held = [];
        if (_heldTemplate != null)
            held = Matches(detail, [new Template(_heldTemplate, _heldKind)], bounds, 0.65, _heldKind);
        if (held.Count > 0 && _heldFullHeight is { } fullHeight)
        {
            double off = _heldFaceOffset!.Value;
            held = held.Select(piece =>
            {
                double top = piece.Top - off;
                return piece with { Top = top, Bottom = top + fullHeight, Width = _heldFullWidth!.Value };
            }).ToList();
        }
        held = held.Where(p => Math.Abs(p.X - bird.X) < 28 &&
            -12 <= p.Top - bird.Bottom && p.Top - bird.Bottom <=
                (p.Kind == "rabbit" && _heldFullHeight == null ? 100 : 40)).ToList();
        if (held.Count == 0)
        {
            held = Matches(detail, templates, bounds, 0.52);
            if (_heldFullHeight is { } height)
                held = held.Select(piece => piece with
                    { Bottom = piece.Top + height, Width = _heldFullWidth!.Value }).ToList();
        }
        held = held.Where(p => Math.Abs(p.X - bird.X) < 28 &&
            -12 <= p.Top - bird.Bottom && p.Top - bird.Bottom <=
                (p.Kind == "rabbit" && _heldFullHeight == null ? 100 : 40)).ToList();
        JengaPiece? carried = null;
        foreach (JengaPiece piece in held)
            if (carried == null || piece.Confidence > carried.Confidence) carried = piece;
        carried ??= JengaImage.UnknownPiece(frame, bird);
        if (carried == null) return (null, bounds);
        if (carried.Bottom - carried.Top < 160 || carried.Top - bird.Bottom > 40)
        {
            JengaPiece? complete = JengaImage.UnknownPiece(frame, bird);
            if (complete != null && Math.Abs(complete.X - carried.X) <= 20 &&
                complete.Top - bird.Bottom < 90 &&
                complete.Bottom - complete.Top >= carried.Bottom - carried.Top + 12)
                carried = complete with { Kind = carried.Kind };
        }
        if (carried.Top - bird.Bottom > 40 && carried.Kind != "rabbit") return (null, bounds);
        return (carried, bounds);
    }

    // _identify_carried：学习裁剪可定位但未识别类别时，每 5 次重试强参考匹配；否则以三个强视角或五个跨水平弧的弱视角投票。
    private JengaPiece IdentifyCarried(Mat detail, JengaPiece carried,
        (double X1, double Y1, double X2, double Y2) bounds)
    {
        if (carried.Kind.Length > 0) return carried;
        if (_heldKind.Length > 0) return carried with { Kind = _heldKind };
        _identityRetry++;
        if (_identityRetry % 5 != 0) return carried;
        var ranked = new List<(double Confidence, string Kind)>();
        foreach (string kind in (string[])["monkey", "owl", "rabbit"])
        {
            var templates = _templates.Where(t => t.Kind == kind).ToList();
            List<JengaPiece> references = Matches(detail, templates, bounds, 0.25);
            var agreeing = references.Where(p => Math.Abs(p.X - carried.X) <= 16 &&
                Math.Abs(p.Top - carried.Top) <= 35 &&
                Math.Abs(p.Bottom - carried.Bottom) <= 35).ToList();
            if (agreeing.Count > 0) ranked.Add((agreeing.Max(p => p.Confidence), kind));
        }
        ranked.Sort((a, b) =>
        {
            int cmp = b.Confidence.CompareTo(a.Confidence);
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(b.Kind, a.Kind);
        });
        if (ranked.Count == 0) return carried;
        var (confidence, kind0) = ranked[0];
        double runnerUp = ranked.Count > 1 ? ranked[1].Confidence : 0.0;
        if (confidence >= 0.72 && runnerUp < 0.72) return carried with { Kind = kind0 };
        if (confidence < 0.40 || confidence - runnerUp < 0.15) return carried;
        using var pixels = PieceTemplate(detail, carried);
        if (_identityCandidate != kind0)
        {
            _identityCandidate = kind0;
            _identityVotes = 0;
            _identityStrongVotes = 0;
            _identityExtent = null;
            _identityPixels?.Dispose();
            _identityPixels = null;
        }
        if (_identityPixels == null || !ArrayEqual(pixels, _identityPixels))
        {
            _identityVotes++;
            if (confidence >= 0.56) _identityStrongVotes++;
            _identityExtent = _identityExtent == null
                ? (carried.X, carried.X)
                : (Math.Min(_identityExtent.Value.Min, carried.X), Math.Max(_identityExtent.Value.Max, carried.X));
            _identityPixels?.Dispose();
            _identityPixels = pixels.Clone();
        }
        double arc = _identityExtent is { } extent ? extent.Max - extent.Min : 0;
        bool confirmed = _identityStrongVotes >= 3 || (_identityVotes >= 5 && arc >= 50);
        return confirmed ? carried with { Kind = kind0 } : carried;
    }

    // detect：先用黄色鸟连通域验证悬挂，失败则用鸟模板匹配；必须恰好 1 个候选，再识别承载面与塔顶。
    public JengaObservation? Detect(Frame frame)
    {
        using var bgr = MinigameVision.Bgr(frame);
        return Detect(bgr);
    }

    public JengaObservation? Detect(Mat bgr)
    {
        using var frame = Normalize(bgr);
        if (frame == null) return null;
        using var gray = new Mat();
        Cv2.CvtColor(frame, gray, ColorConversionCodes.BGR2GRAY);
        using var small = ResizeTo(gray, 960, 540);
        using var detail = Highpass(small);
        var templates = new List<Template>(_templates);
        foreach (List<Template> group in _learned) templates.AddRange(group);
        var candidates = new List<(JengaPiece Bird, JengaPiece Carried,
            (double X1, double Y1, double X2, double Y2) Bounds)>();
        // 黄色翅膀可能与颈部连通域尺寸相同；真正的颈部是下方有完整雕塑的候选，仅有两个黄色块不代表未知鸟。
        foreach (JengaPiece bird in JengaImage.FindBirds(frame))
        {
            var (candidateCarried, bounds) = CarriedBelow(frame, detail, bird, templates);
            if (candidateCarried != null) candidates.Add((bird, candidateCarried, bounds));
        }
        if (candidates.Count != 1)
        {
            candidates.Clear();
            foreach (JengaPiece bird in Matches(detail, _birdTemplates, (520, 0, 1440, 450), 0.60))
            {
                var (fallbackCarried, bounds) = CarriedBelow(frame, detail, bird, templates);
                if (fallbackCarried != null) candidates.Add((bird, fallbackCarried, bounds));
            }
        }
        if (candidates.Count != 1) return null;
        var (chosenBird, chosenCarried, heldBounds) = candidates[0];
        JengaPiece carried = IdentifyCarried(detail, chosenCarried, heldBounds);
        var nativeShapes = new Dictionary<string, (double Height, double Width)>
        {
            ["monkey"] = (0.754531, 0.5303),
            ["owl"] = (0.758492, 0.5175),
            ["rabbit"] = (0.894245, 0.357515),
        };
        if (nativeShapes.TryGetValue(carried.Kind, out var shape) && _pixelsPerUnit is { } ppu)
        {
            double height = shape.Height, width = shape.Width;
            if (150 < ppu && ppu < 300 &&
                0.75 * width * ppu <= carried.Width && carried.Width <= 1.2 * width * ppu &&
                -12 <= carried.Top - chosenBird.Bottom && carried.Top - chosenBird.Bottom <= 35 &&
                (carried.Kind == "rabbit" ? 180 : 150) <= carried.Bottom - carried.Top &&
                carried.Bottom - carried.Top <= (carried.Kind == "rabbit" ? 235 : 200))
            {
                // 已知网格与本轮测得的投影给出完整高度，即使深色脚消失。保留观测到的上部锚点；
                // 绝不为未知/残缺面部校准比例，也不从当前背景轮廓猜比例。
                _heldFullHeight = height * ppu;
                _heldFullWidth = carried.Width;
                // 兔耳又高又稀疏，追踪其带纹理的下半身到脚，同时保留原生完整高度。
                _heldFaceOffset = carried.Kind == "rabbit" ? _heldFullHeight - 80 : 8.0;
                carried = carried with { Bottom = carried.Top + _heldFullHeight.Value };
            }
        }
        // 归一化相关可能匹配模糊栏杆再缓存背景裁剪来强化它。两件雕塑都在焦内：与手中雕塑比较同帧高频纹理。
        using var carriedPatch = PieceTemplate(detail, carried);
        double carriedTexture = MeanAbs(carriedPatch);

        bool InFocus(JengaPiece piece)
        {
            using var texture = PieceTemplate(detail, piece);
            return MeanAbs(texture) >= Math.Max(3.0, carriedTexture * 0.5) && MeanAbove(texture, 5) >= 0.23;
        }

        double ConfidenceFloor(JengaPiece piece)
        {
            // 火花会降低已验证新塔顶的参考相关；仅对前一承接面上、在实测世界-像素比例下完整且纹理密集的身体放宽。
            var heights = new Dictionary<string, double> { ["monkey"] = 0.754531, ["owl"] = 0.758492, ["rabbit"] = 0.894245 };
            if (_towerTemplate == null && _towerKind.Length > 0 && piece.Kind == _towerKind && _towerLast != null &&
                _pixelsPerUnit is { } scale && heights.TryGetValue(piece.Kind, out double h) &&
                Math.Abs(piece.X - _towerLast.X) <= 60 && Math.Abs(piece.Top - _towerLast.Top) <= 60 &&
                0.70 * h * scale <= piece.Bottom - piece.Top && piece.Bottom - piece.Top <= 1.25 * h * scale)
            {
                using var patch = PieceTemplate(detail, piece);
                if (MeanAbove(patch, 5) >= 0.55) return 0.46;
            }
            return 0.50;
        }

        List<JengaPiece> ReceivingFaces(List<JengaPiece> pieces) => pieces.Where(p =>
            p.Confidence >= ConfidenceFloor(p) && p.Top - carried.Bottom > 100 && InFocus(p) &&
            // 未发生放置时，相似的下层身体不能成为塔顶。
            (_towerLast == null || p.Top <= _towerLast.Top + 60)).ToList();

        List<JengaPiece> tower = [];
        var towerTemplates = templates;
        if (_towerKind.Length > 0)
            // 成功放置固定新承接面的身份，即便相机移动后外观必须重新获取。
            towerTemplates = templates.Where(t => t.Kind.Length == 0 || t.Kind == _towerKind).ToList();
        if (_towerLast != null && _towerTemplate != null)
        {
            JengaPiece p0 = _towerLast;
            var bounds = (100.0, Math.Max(570, p0.Top - 45), 1820.0, Math.Min(1060, p0.Bottom + 45));
            List<Mat> variants = TrackingVariants(_towerTemplate);
            try
            {
                tower = Matches(detail, variants.Select(v => new Template(v, _towerKind)).ToList(), bounds,
                    0.75, _towerKind);
            }
            finally { foreach (Mat variant in variants) variant.Dispose(); }
            if (_towerFullHeight is { } fullHeight)
                tower = tower.Select(p => p with { Bottom = p.Top + fullHeight }).ToList();
            tower = ReceivingFaces(tower);
        }
        if (tower.Count == 0)
            tower = ReceivingFaces(Matches(detail, towerTemplates, (100, 570, 1820, 1060), 0.40));
        if (tower.Count == 0) return null;
        // 塔是一列。弱背景匹配不能只因位于扩大搜索 ROI 更高处就压过清晰雕塑；
        // 缓存更高裁剪前要求可比的参考证据，否则栏杆会成为自己的近完美模板。
        JengaPiece anchor = tower[0];
        foreach (JengaPiece piece in tower)
            if (piece.Confidence > anchor.Confidence) anchor = piece;
        tower = tower.Where(p => Math.Abs(p.X - anchor.X) <= Math.Max(60, anchor.Width * 0.6) &&
            p.Confidence >= Math.Max(ConfidenceFloor(p), anchor.Confidence * 0.90)).ToList();
        if (tower.Count == 0) return null;
        JengaPiece top = tower[0];
        foreach (JengaPiece piece in tower)
            if (piece.Top < top.Top) top = piece;
        _towerLast = top;
        _towerFullHeight = top.Bottom - top.Top;
        JengaPiece face = top with
            { Bottom = top.Top + Math.Max(50, Math.Min(80, _towerFullHeight.Value * 0.45)) };
        // 追踪承接面。高摆动时躯干和脚绕它旋转，匹配全身会移动塔顶尖锚；把完整高度单独保存，避免追踪裁剪变成新的身体。
        SetTowerTemplate(PieceTemplate(detail, face));
        TrackCarried(detail, carried);
        _heldKind = carried.Kind;
        _towerKind = top.Kind;
        return new JengaObservation(carried, top, chosenBird);
    }

    // _track_carried：保留完整身体锚点，同时追踪其上稳定纹理；先用 5 个以上跨 80 像素的样本拟合完整高度与宽度。
    private void TrackCarried(Mat detail, JengaPiece carried)
    {
        if (_heldFullHeight == null)
        {
            double height = carried.Bottom - carried.Top;
            double ratio = height / Math.Max(1, carried.Width);
            if (160 <= height && height <= 222 && (carried.Kind.Length > 0 || 1.2 <= ratio && ratio <= 1.6))
            {
                if (_heldShapeSamples.Count > 0 &&
                    (Math.Abs(height - Median(_heldShapeSamples.Select(p => p.Bottom - p.Top))) > 6 ||
                     Math.Abs(carried.Width - Median(_heldShapeSamples.Select(p => p.Width))) > 8))
                    _heldShapeSamples.Clear();
                if (_heldShapeSamples.Count == 0 ||
                    Math.Abs(carried.X - _heldShapeSamples[^1].X) > 2 ||
                    Math.Abs(carried.Top - _heldShapeSamples[^1].Top) > 2)
                    _heldShapeSamples.Add(carried);
                while (_heldShapeSamples.Count > 8) _heldShapeSamples.RemoveAt(0);
                if (_heldShapeSamples.Count >= 5 &&
                    _heldShapeSamples.Max(p => p.X) - _heldShapeSamples.Min(p => p.X) >= 80)
                {
                    _heldFullHeight = Median(_heldShapeSamples.Select(p => p.Bottom - p.Top));
                    _heldFullWidth = Median(_heldShapeSamples.Select(p => p.Width));
                    if (carried.Kind == "rabbit") _heldFaceOffset = _heldFullHeight - 80;
                    else _heldFaceOffset = _heldFullHeight > 185 ? _heldFullHeight * 0.25 : 8.0;
                }
            }
        }
        if (_heldFullHeight == null)
            SetHeldTemplate(PieceTemplate(detail, carried));
        else
        {
            double top = carried.Top + _heldFaceOffset!.Value;
            var face = carried with { Top = top, Bottom = top + Math.Min(80, _heldFullHeight.Value * 0.45) };
            SetHeldTemplate(PieceTemplate(detail, face));
        }
    }

    // _piece_template：细节图是 960×540，所有坐标除以 2 后取整（Python round）。
    private static Mat PieceTemplate(Mat detail, JengaPiece piece)
    {
        int x1 = (int)Math.Round((piece.X - piece.Width / 2) / 2);
        int x2 = (int)Math.Round((piece.X + piece.Width / 2) / 2);
        int y1 = (int)Math.Round(piece.Top / 2);
        int y2 = (int)Math.Round(piece.Bottom / 2);
        x1 = Math.Clamp(x1, 0, detail.Width); x2 = Math.Clamp(x2, 0, detail.Width);
        y1 = Math.Clamp(y1, 0, detail.Height); y2 = Math.Clamp(y2, 0, detail.Height);
        if (x2 <= x1 || y2 <= y1) return new Mat();
        using var view = new Mat(detail, new Rect(x1, y1, x2 - x1, y2 - y1));
        return view.Clone();
    }

    // _tracking_variants：塔在帧处理期间可能转几度；重捕获时保持同一承接面锚点，不切换到不同裁剪的全身参考。
    private static List<Mat> TrackingVariants(Mat template)
    {
        var variants = new List<Mat>(3);
        foreach (double angle in new[] { -8.0, 0.0, 8.0 }) variants.Add(Rotate(template, angle));
        return variants;
    }

    private void SetHeldTemplate(Mat value)
    {
        _heldTemplate?.Dispose();
        _heldTemplate = value;
    }

    private void SetTowerTemplate(Mat value)
    {
        _towerTemplate?.Dispose();
        _towerTemplate = value;
    }

    /// <summary>reset_tracking(clear_learned=False)：清除本轮追踪/拟合约束；clearLearned 同时丢弃已学模板。</summary>
    public void ResetTracking(bool clearLearned = false)
    {
        if (clearLearned)
        {
            foreach (List<Template> group in _learned)
                foreach (Template template in group) template.Detail.Dispose();
            _learned.Clear();
        }
        _pixelsPerUnit = null;
        _towerLast = null;
        _towerTemplate?.Dispose(); _towerTemplate = null;
        _towerFullHeight = null;
        _heldTemplate?.Dispose(); _heldTemplate = null;
        _heldFullHeight = null;
        _heldFullWidth = null;
        _heldFaceOffset = null;
        _heldShapeSamples.Clear();
        _heldKind = _towerKind = "";
        _identityRetry = 0;
        _identityCandidate = "";
        _identityVotes = 0;
        _identityStrongVotes = 0;
        _identityExtent = null;
        _identityPixels?.Dispose(); _identityPixels = null;
    }

    /// <summary>learn：缓存已验证的悬挂造型；只有成功结果才建立新塔顶。placement_confirmed=false 时保留造型但清空追踪。</summary>
    public void Learn(Frame frame, JengaPiece piece, bool placementConfirmed = true)
    {
        using var bgr = MinigameVision.Bgr(frame);
        using var normalized = Normalize(bgr);
        if (normalized == null) return;
        int x1 = (int)Math.Round(piece.X - piece.Width / 2);
        int x2 = (int)Math.Round(piece.X + piece.Width / 2);
        int y1 = (int)Math.Round(piece.Top), y2 = (int)Math.Round(piece.Bottom);
        x1 = Math.Clamp(x1, 0, normalized.Width); x2 = Math.Clamp(x2, 0, normalized.Width);
        y1 = Math.Clamp(y1, 0, normalized.Height); y2 = Math.Clamp(y2, 0, normalized.Height);
        if (x2 <= x1 || y2 <= y1) return;
        using var crop = new Mat(normalized, new Rect(x1, y1, x2 - x1, y2 - y1));
        using var gray = new Mat();
        Cv2.CvtColor(crop, gray, ColorConversionCodes.BGR2GRAY);
        var group = new List<Template>();
        foreach (Mat variant in Variants(gray)) group.Add(new Template(variant, piece.Kind));
        _learned.Add(group);
        while (_learned.Count > 3)
        {
            foreach (Template template in _learned[0]) template.Detail.Dispose();
            _learned.RemoveAt(0);
        }
        if (!placementConfirmed)
        {
            // 造型是真实的，即使 Miss；但 Miss 或未读结果都不能证明承接面身份或相机高度。
            ResetTracking();
            return;
        }
        // 重新获取新的上部外观。保留此前高度约束：相机跟随新塔顶，前一图腾下移一个完整雕塑，不能再次成为承接面。
        _towerTemplate?.Dispose(); _towerTemplate = null;
        _towerKind = piece.Kind;
        _heldTemplate?.Dispose(); _heldTemplate = null;
        _heldFullHeight = null;
        _heldFullWidth = null;
        _heldFaceOffset = null;
        _heldShapeSamples.Clear();
        _heldKind = "";
        _identityRetry = 0;
        _identityCandidate = "";
        _identityVotes = 0;
        _identityStrongVotes = 0;
        _identityExtent = null;
        _identityPixels?.Dispose(); _identityPixels = null;
    }

    /// <summary>placement_result：独立于图腾计数的结算文字判定；结果模板按名称聚合 5 个尺度，要求 ≥0.60 且领先 ≥0.20。</summary>
    public string? PlacementResult(Frame frame)
    {
        using var bgr = MinigameVision.Bgr(frame);
        using var normalized = Normalize(bgr);
        if (normalized == null) return null;
        using var gray = new Mat();
        Cv2.CvtColor(normalized, gray, ColorConversionCodes.BGR2GRAY);
        using var crop = new Mat(gray, new Rect(250, 250, 1000, 670));
        using var small = Resize(crop, 0.5, 0.5);
        using var detail = Highpass(small);
        var confidences = new List<(string Name, double Confidence)>();
        foreach (var (name, templates) in _results)
        {
            double confidence = 0.0;
            foreach (Mat template in templates)
            {
                if (template.Width > detail.Width || template.Height > detail.Height) continue;
                using var scores = new Mat();
                Cv2.MatchTemplate(detail, template, scores, TemplateMatchModes.CCoeffNormed);
                Cv2.MinMaxLoc(scores, out _, out double score, out _, out _);
                confidence = Math.Max(confidence, score);
            }
            confidences.Add((name, confidence));
        }
        var ranked = confidences.OrderByDescending(item => item.Confidence).ToList();
        if (ranked.Count > 0 && ranked[0].Confidence >= 0.60 &&
            (ranked.Count == 1 || ranked[0].Confidence - ranked[1].Confidence >= 0.20))
            return ranked[0].Name;
        return null;
    }

    private static double MeanAbs(Mat values)
    {
        if (values.Empty()) return double.NaN;
        values.GetArray(out float[] data);
        if (data.Length == 0) return double.NaN;
        double sum = 0;
        foreach (float value in data) sum += Math.Abs(value);
        return sum / data.Length;
    }

    private static double MeanAbove(Mat values, double threshold)
    {
        if (values.Empty()) return double.NaN;
        values.GetArray(out float[] data);
        if (data.Length == 0) return double.NaN;
        int count = 0;
        foreach (float value in data) if (Math.Abs(value) > threshold) count++;
        return count / (double)data.Length;
    }

    private static bool ArrayEqual(Mat a, Mat b)
    {
        if (a.Rows != b.Rows || a.Cols != b.Cols || a.Type() != b.Type()) return false;
        a.GetArray(out float[] left);
        b.GetArray(out float[] right);
        return left.AsSpan().SequenceEqual(right);
    }

    private static double Median(IEnumerable<double> values)
    {
        double[] sorted = values.OrderBy(v => v).ToArray();
        if (sorted.Length == 0) return double.NaN;
        int middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    public void Dispose()
    {
        foreach (Mat mat in _owned) mat.Dispose();
        foreach (List<Template> group in _learned)
            foreach (Template template in group) template.Detail.Dispose();
        _learned.Clear();
        _heldTemplate?.Dispose(); _heldTemplate = null;
        _towerTemplate?.Dispose(); _towerTemplate = null;
        _identityPixels?.Dispose(); _identityPixels = null;
    }
}
