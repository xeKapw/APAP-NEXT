using Apap.Core;
using Apap.Games.AzurPromilia.Vision;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Minigames;

/// <summary>颜色带检测的全部阈值（对应 TreasureBandDetector.BandThresholds）。</summary>
public sealed record TreasureBandThresholds
{
    /// <summary>HSV 下限。色相不限，默认 (0,0,190)。</summary>
    public (int H, int S, int V) Lower { get; init; } = (0, 0, 190);
    /// <summary>HSV 上限。默认 (180,80,255)。</summary>
    public (int H, int S, int V) Upper { get; init; } = (180, 80, 255);
    public int MorphKernel { get; init; } = 3;
    public int MinArea { get; init; } = 300;
    public int MaxWidth { get; init; } = 30;
    public int MinHeight { get; init; } = 30;
    public double MinAspect { get; init; } = 2.0;
    /// <summary>距 ROI 左右边缘小于等于该值视为轨道边框。</summary>
    public int EdgeMargin { get; init; } = 1;
    public string BoxName { get; init; } = "treasure_band";

    public static TreasureBandThresholds Default { get; } = new();

    /// <summary>返回改写了部分阈值的副本（对应 Python BandThresholds.with_）。</summary>
    public TreasureBandThresholds With(
        (int H, int S, int V)? lower = null, (int H, int S, int V)? upper = null,
        int? morphKernel = null, int? minArea = null, int? maxWidth = null,
        int? minHeight = null, double? minAspect = null, int? edgeMargin = null,
        string? boxName = null) => this with
    {
        Lower = lower ?? Lower, Upper = upper ?? Upper, MorphKernel = morphKernel ?? MorphKernel,
        MinArea = minArea ?? MinArea, MaxWidth = maxWidth ?? MaxWidth, MinHeight = minHeight ?? MinHeight,
        MinAspect = minAspect ?? MinAspect, EdgeMargin = edgeMargin ?? EdgeMargin, BoxName = boxName ?? BoxName
    };
}

/// <summary>单个连通域的判定结果（对应 Python BandDetection）。</summary>
public sealed record TreasureBandDetection(bool Matched, PixelRect? Box, string Failed,
    int Width, int Height, int Area, double Aspect, int X, int Y, double Confidence, string Name);

/// <summary>
/// 宝箱开锁视觉：颜色带完整检测逻辑（TreasureBandDetector 的 C# 移植）加图标 / 钥匙模板识别。
/// 检测在传入画面的原始分辨率上执行（原 ok-script 会按当前分辨率缩放模板和搜索框，不缩放整帧）。
/// 返回坐标均为该画面的像素坐标。
/// </summary>
public sealed class TreasureVision : IDisposable
{
    public const int ReferenceWidth = 1920;
    public const int ReferenceHeight = 1080;
    private const double MatchThreshold = 0.8;
    private const double IconVarianceX = 0.01, IconVarianceY = 0.01;
    private const int IconX = 918, IconY = 335, IconWidth = 85, IconHeight = 126;
    private const int KeyX = 1243, KeyY = 408, KeyWidth = 21, KeyHeight = 27;

    public sealed record TreasureRead(bool Visible, PixelRect? Icon, PixelRect? Key,
        List<MinigameBand> Bands, double[] Presence)
    {
        /// <summary>本次检测的全部连通域（含被过滤项与失败原因）。</summary>
        public IReadOnlyList<TreasureBandDetection> Detections { get; init; } = [];
        public double IconScore { get; init; }
        public double KeyScore { get; init; }
    }

    private readonly Mat _icon, _key;
    private Mat? _scaledIcon, _scaledKey;
    private int _scaledWidth = -1, _scaledHeight = -1;
    private int _iconX, _iconY, _iconW, _iconH;

    public TreasureVision(string assetDirectory) : this(assetDirectory, TreasureBandThresholds.Default) { }

    public TreasureVision(string assetDirectory, TreasureBandThresholds thresholds)
    {
        Thresholds = thresholds;
        _icon = Cv2.ImRead(Path.Combine(assetDirectory, "treasure_icon.png"), ImreadModes.Color);
        _key = Cv2.ImRead(Path.Combine(assetDirectory, "treasure_key_icon.png"), ImreadModes.Color);
        if (_icon.Empty() || _key.Empty()) throw new DataError("minigame.templatesMissing");
    }

    public TreasureBandThresholds Thresholds { get; }

    // ── 区域（比例坐标，取自 1920x1080 实测；原任务经 BaseGameTask 保留三位小数） ──
    // 颜色带轨道：x 1305~1348, y 251~840（原值 0.6797,0.2324,0.7021,0.7778）
    public static PixelRect BandRegion(int width, int height) =>
        RelativeBox(width, height, Ratio(0.6797), Ratio(0.2324), Ratio(0.7021), Ratio(0.7778));

    // 钥匙：模板标在 x 1243、y 408，但会沿轨道上下滑动，所以必须显式给整条轨道的搜索框。
    public static PixelRect KeyRegion(int width, int height) =>
        RelativeBox(width, height, Ratio(0.630), Ratio(0.200), Ratio(0.700), Ratio(0.820));

    private static double Ratio(double value) => Math.Round(value, 3, MidpointRounding.ToEven);

    private static PixelRect RelativeBox(int width, int height, double x, double y, double toX, double toY) =>
        new((int)Math.Round(x * width), (int)Math.Round(y * height),
            Math.Max(1, (int)Math.Round((toX - x) * width)),
            Math.Max(1, (int)Math.Round((toY - y) * height)));

    /// <summary>按当前分辨率缩放尺寸类阈值（min_area 按平方，宽高按线性）。</summary>
    public static TreasureBandThresholds ScaleForResolution(TreasureBandThresholds thresholds, int width, int height)
    {
        double scale = Math.Min(width / (double)ReferenceWidth, height / (double)ReferenceHeight);
        return thresholds with
        {
            MinArea = Math.Max(60, (int)Math.Round(thresholds.MinArea * scale * scale)),
            MaxWidth = Math.Max(12, (int)Math.Round(thresholds.MaxWidth * scale)),
            MinHeight = Math.Max(12, (int)Math.Round(thresholds.MinHeight * scale))
        };
    }

    /// <summary>位置容差（像素），按当前分辨率缩放（scale_distance）。</summary>
    public static int ScaleDistance(int value, int width, int height) =>
        Math.Max(1, (int)Math.Round(value * Math.Min(width / (double)ReferenceWidth, height / (double)ReferenceHeight)));

    // ── 对外检测 API ─────────────────────────────────────────

    /// <summary>检测默认轨道 ROI 内的颜色带（任务级：阈值随分辨率缩放）。</summary>
    public List<MinigameBand> Bands(Mat bgr)
    {
        if (bgr.Empty()) return [];
        EnsureScaled(bgr.Width, bgr.Height);
        var thresholds = ScaleForResolution(Thresholds, bgr.Width, bgr.Height);
        var detections = AnalyzeCore(bgr, BandRegion(bgr.Width, bgr.Height), thresholds, null);
        return Matched(detections);
    }

    /// <summary>检测任意 box 内的所有连通域（默认使用本实例的未缩放阈值，对应 TreasureBandDetector.analyze）。</summary>
    public List<TreasureBandDetection> Analyze(Mat frame, PixelRect box,
        TreasureBandThresholds? thresholds = null, string? name = null) =>
        AnalyzeCore(frame, box, thresholds ?? Thresholds, name);

    /// <summary>检测任意 box 内的颜色带（只返回命中项；对应 TreasureBandDetector.find）。</summary>
    public List<MinigameBand> Find(Mat frame, PixelRect box,
        TreasureBandThresholds? thresholds = null, string? name = null) =>
        Matched(Analyze(frame, box, thresholds, name));

    private static List<MinigameBand> Matched(List<TreasureBandDetection> detections) =>
        detections.Where(item => item.Matched && item.Box.HasValue)
            .Select(item => new MinigameBand(item.X, item.Y, item.Width, item.Height)).ToList();

    private List<TreasureBandDetection> AnalyzeCore(Mat frame, PixelRect box,
        TreasureBandThresholds thresholds, string? name)
    {
        if (frame.Empty()) return [];
        var area = ClampBox(box, frame.Width, frame.Height);
        if (area.Width <= 0 || area.Height <= 0) return [];
        using var roi = new Mat(frame, new Rect(area.X, area.Y, area.Width, area.Height));
        using var mask = Mask(roi, thresholds);
        Cv2.FindContours(mask, out Point[][] contours, out _, RetrievalModes.External,
            ContourApproximationModes.ApproxSimple);
        var results = new List<TreasureBandDetection>(contours.Length);
        int roiW = mask.Width;
        foreach (Point[] contour in contours)
        {
            Rect rect = Cv2.BoundingRect(contour);
            int bx = rect.X, by = rect.Y, bw = rect.Width, bh = rect.Height;
            int areaPixels = bw * bh;
            double aspect = bh / (double)Math.Max(bw, 1);
            int px = area.X + bx, py = area.Y + by;
            string failed = "";
            if (areaPixels < thresholds.MinArea) failed = "area";
            else if (bw > thresholds.MaxWidth) failed = "too_wide";
            else if (bh < thresholds.MinHeight) failed = "too_short";
            else if (aspect < thresholds.MinAspect) failed = "not_vertical";
            else if (bx <= thresholds.EdgeMargin || bx + bw >= roiW - thresholds.EdgeMargin) failed = "on_edge";
            results.Add(new TreasureBandDetection(failed.Length == 0,
                failed.Length == 0 ? new PixelRect(px, py, bw, bh) : null, failed,
                bw, bh, areaPixels, aspect, px, py,
                failed.Length == 0 ? BandConfidence(aspect, bh) : 0, name ?? thresholds.BoxName));
        }
        // Python list.sort(key=y) 是稳定排序；LINQ OrderBy 同样稳定。
        return results.OrderBy(item => item.Y).ToList();
    }

    // ── 存在性 / 几何工具 ─────────────────────────────────────

    /// <summary>统计 bbox 内落入 HSV 区间的像素占比（已开运算、保留四位小数）。</summary>
    public double Presence(Mat frame, MinigameBand band) =>
        Presence(frame, new PixelRect(band.X, band.Y, band.Width, band.Height));

    public double Presence(Mat frame, PixelRect box) => PresenceCore(frame, box, Thresholds);

    /// <summary>直接对传入帧调用，不经过整帧 BGR 归一化；用于抗钥匙遮挡的消失判定。</summary>
    public double Presence(Frame frame, MinigameBand band)
    {
        using var view = frame.View();
        return PresenceCore(view, new PixelRect(band.X, band.Y, band.Width, band.Height), Thresholds);
    }

    private static double PresenceCore(Mat frame, PixelRect box, TreasureBandThresholds thresholds)
    {
        if (frame.Empty()) return 0.0;
        var area = ClampBox(box, frame.Width, frame.Height);
        if (area.Width <= 0 || area.Height <= 0) return 0.0;
        using var roi = new Mat(frame, new Rect(area.X, area.Y, area.Width, area.Height));
        using var mask = Mask(roi, thresholds);
        double ratio = Cv2.CountNonZero(mask) / (double)(area.Width * area.Height);
        return Math.Round(ratio, 4, MidpointRounding.ToEven);
    }

    public static PixelRect ClampBox(PixelRect box, int frameWidth, int frameHeight)
    {
        int x = Math.Max(0, Math.Min(box.X, Math.Max(0, frameWidth - 1)));
        int y = Math.Max(0, Math.Min(box.Y, Math.Max(0, frameHeight - 1)));
        int width = Math.Max(0, Math.Min(box.Width, frameWidth - x));
        int height = Math.Max(0, Math.Min(box.Height, frameHeight - y));
        return new PixelRect(x, y, width, height);
    }

    public static List<(int Top, int Bottom)> YRanges(IEnumerable<PixelRect> boxes) =>
        boxes.OrderBy(box => box.Y).Select(box => (box.Y, box.Y + box.Height)).ToList();

    public static List<(int Top, int Bottom)> YRanges(IEnumerable<MinigameBand> bands) =>
        bands.OrderBy(band => band.Y).Select(band => (band.Y, band.Y + band.Height)).ToList();

    /// <summary>Y 区间包含 centerY 的第一条带（上下端点均包含，对应 hit_by_center_y）。</summary>
    public static MinigameBand? HitByCenterY(IEnumerable<MinigameBand> boxes, int centerY)
    {
        foreach (MinigameBand box in boxes)
            if (box.Y <= centerY && centerY <= box.Y + box.Height) return box;
        return null;
    }

    public static PixelRect? HitByCenterY(IEnumerable<PixelRect> boxes, int centerY)
    {
        foreach (PixelRect box in boxes)
            if (box.Y <= centerY && centerY <= box.Y + box.Height) return box;
        return null;
    }

    /// <summary>与 ok.Box.center() 一致：整数坐标加半宽高后 round（.5 时取偶）。</summary>
    public static Pixel CenterOf(PixelRect box) =>
        new((int)Math.Round(box.X + box.Width / 2.0), (int)Math.Round(box.Y + box.Height / 2.0));

    public static Pixel CenterOf(MinigameBand band) =>
        new((int)Math.Round(band.X + band.Width / 2.0), (int)Math.Round(band.Y + band.Height / 2.0));

    /// <summary>形状置信度 0.5~1.0，仅用于展示 / 排序。</summary>
    public static double BandConfidence(double aspect, int height)
    {
        double aspectScore = Math.Min(1.0, aspect / 4.0);
        double heightScore = Math.Min(1.0, height / 80.0);
        return Math.Round(0.5 + 0.5 * (aspectScore + heightScore) / 2.0, 4, MidpointRounding.ToEven);
    }

    // ── 模板识别（对应 find_one 的默认 0.8 阈值、BGR TM_CCOEFF_NORMED、颜色模板） ──

    public TreasureRead Read(Frame frame)
    {
        using var bgr = MinigameVision.Bgr(frame);
        EnsureScaled(bgr.Width, bgr.Height);
        var icon = FindIcon(bgr, out double iconScore);
        var key = FindKey(bgr, out double keyScore);
        var thresholds = ScaleForResolution(Thresholds, bgr.Width, bgr.Height);
        var detections = AnalyzeCore(bgr, BandRegion(bgr.Width, bgr.Height), thresholds, null);
        var bands = Matched(detections);
        var presence = new double[bands.Count];
        for (int i = 0; i < bands.Count; i++)
        {
            var band = bands[i];
            presence[i] = PresenceCore(bgr, new PixelRect(band.X, band.Y, band.Width, band.Height), Thresholds);
        }
        return new TreasureRead(icon.HasValue && key.HasValue && bands.Count > 0, icon, key, bands, presence)
        {
            Detections = detections, IconScore = iconScore, KeyScore = keyScore
        };
    }

    public bool Visible(Frame frame)
    {
        using var bgr = MinigameVision.Bgr(frame);
        EnsureScaled(bgr.Width, bgr.Height);
        if (FindIcon(bgr, out _) is null) return false;
        if (FindKey(bgr, out _) is null) return false;
        var thresholds = ScaleForResolution(Thresholds, bgr.Width, bgr.Height);
        return AnalyzeCore(bgr, BandRegion(bgr.Width, bgr.Height), thresholds, null).Any(item => item.Matched);
    }

    /// <summary>旧公开入口：只判断宝箱图标。完整开锁可见性请用 Visible(Frame) / Read(Frame).Visible。</summary>
    public bool IsVisible(Mat bgr) => Icon(bgr) is not null;

    /// <summary>原 _lock_visible：宝箱图标、钥匙与至少一条颜色带同时可见。</summary>
    public bool LockVisible(Mat bgr) => Icon(bgr) is not null && Key(bgr) is not null && Bands(bgr).Count > 0;

    public PixelRect? Icon(Mat bgr)
    {
        if (bgr.Empty()) return null;
        EnsureScaled(bgr.Width, bgr.Height);
        return FindIcon(bgr, out _);
    }

    public PixelRect? Key(Mat bgr)
    {
        if (bgr.Empty()) return null;
        EnsureScaled(bgr.Width, bgr.Height);
        return FindKey(bgr, out _);
    }

    private PixelRect? FindIcon(Mat bgr, out double score)
    {
        double xOffset = bgr.Width * IconVarianceX;
        double yOffset = bgr.Height * IconVarianceY;
        int x1 = Math.Max(0, (int)Math.Round(_iconX - xOffset));
        int y1 = Math.Max(0, (int)Math.Round(_iconY - yOffset));
        int x2 = Math.Min(bgr.Width, (int)Math.Round(_iconX + _iconW + xOffset));
        int y2 = Math.Min(bgr.Height, (int)Math.Round(_iconY + _iconH + yOffset));
        return MatchBest(bgr, _scaledIcon ?? _icon, x1, y1, x2, y2, out score);
    }

    private PixelRect? FindKey(Mat bgr, out double score)
    {
        var box = KeyRegion(bgr.Width, bgr.Height);
        int x1 = Math.Max(box.X, 0), y1 = Math.Max(box.Y, 0);
        int x2 = Math.Min(box.X + box.Width, bgr.Width), y2 = Math.Min(box.Y + box.Height, bgr.Height);
        return MatchBest(bgr, _scaledKey ?? _key, x1, y1, x2, y2, out score);
    }

    private static PixelRect? MatchBest(Mat image, Mat template, int x1, int y1, int x2, int y2, out double score)
    {
        score = -1;
        int width = x2 - x1, height = y2 - y1;
        if (width <= 0 || height <= 0 || template.Width > width || template.Height > height) return null;
        using var search = new Mat(image, new Rect(x1, y1, width, height));
        using var scores = new Mat();
        Cv2.MatchTemplate(search, template, scores, TemplateMatchModes.CCoeffNormed);
        Cv2.MinMaxLoc(scores, out _, out double high, out _, out Point best);
        if (!double.IsFinite(high)) return null;
        score = high;
        if (high < MatchThreshold) return null;
        return new PixelRect(x1 + best.X, y1 + best.Y, template.Width, template.Height);
    }

    private void EnsureScaled(int width, int height)
    {
        if (_scaledWidth == width && _scaledHeight == height) return;
        _scaledIcon?.Dispose();
        _scaledKey?.Dispose();
        _scaledIcon = null;
        _scaledKey = null;
        _scaledWidth = width;
        _scaledHeight = height;
        double scale = width == ReferenceWidth && height == ReferenceHeight
            ? 1.0
            : Math.Min(width / (double)ReferenceWidth, height / (double)ReferenceHeight);
        (_iconX, _iconY, _iconW, _iconH) = AdjustFeature(IconX, IconY, IconWidth, IconHeight, width, height, scale);
        (_, _, int keyW, int keyH) = AdjustFeature(KeyX, KeyY, KeyWidth, KeyHeight, width, height, scale);
        if (_iconW != _icon.Width || _iconH != _icon.Height)
        {
            _scaledIcon = new Mat();
            Cv2.Resize(_icon, _scaledIcon, new Size(_iconW, _iconH), 0, 0, InterpolationFlags.Linear);
        }
        if (keyW != _key.Width || keyH != _key.Height)
        {
            _scaledKey = new Mat();
            Cv2.Resize(_key, _scaledKey, new Size(keyW, keyH), 0, 0, InterpolationFlags.Linear);
        }
    }

    private static (int X, int Y, int W, int H) AdjustFeature(
        int x, int y, int w, int h, int screenWidth, int screenHeight, double scale)
    {
        int scaledW = Math.Max(1, (int)Math.Round(w * scale));
        int scaledH = Math.Max(1, (int)Math.Round(h * scale));
        return (ScaleByAnchor(x, ReferenceWidth, screenWidth, scale),
            ScaleByAnchor(y, ReferenceHeight, screenHeight, scale), scaledW, scaledH);
    }

    private static int ScaleByAnchor(int value, int imageDimension, int screenDimension, double scale) =>
        value > imageDimension / 2
            ? screenDimension - (int)Math.Round((imageDimension - value) * scale)
            : (int)Math.Round(value * scale);

    // ── HSV / 形态学 / 轮廓 ───────────────────────────────────

    private static Mat Mask(Mat image, TreasureBandThresholds thresholds)
    {
        Mat? converted = null;
        Mat bgr = image;
        try
        {
            if (image.Channels() == 1)
            {
                converted = new Mat();
                Cv2.CvtColor(image, converted, ColorConversionCodes.GRAY2BGR);
                bgr = converted;
            }
            else if (image.Channels() == 4)
            {
                converted = new Mat();
                Cv2.CvtColor(image, converted, ColorConversionCodes.BGRA2BGR);
                bgr = converted;
            }
            using var hsv = new Mat();
            Cv2.CvtColor(bgr, hsv, ColorConversionCodes.BGR2HSV);
            var lower = thresholds.Lower;
            var upper = thresholds.Upper;
            var mask = new Mat();
            Cv2.InRange(hsv, new Scalar(lower.H, lower.S, lower.V), new Scalar(upper.H, upper.S, upper.V), mask);
            int size = Math.Max(1, thresholds.MorphKernel);
            if (size > 1)
            {
                using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(size, size));
                Cv2.MorphologyEx(mask, mask, MorphTypes.Open, kernel);
            }
            return mask;
        }
        finally
        {
            converted?.Dispose();
        }
    }

    public void Dispose()
    {
        _scaledIcon?.Dispose();
        _scaledKey?.Dispose();
        _icon.Dispose();
        _key.Dispose();
    }
}
