using OpenCvSharp;

namespace Apap.Games.AzurPromilia.Farm;

/// <summary>The "Lv" prefix of a mob nameplate: six grey scales, at most four peaks per scale.</summary>
internal static class Nameplates
{
    public const double MatchThreshold = 0.62, MinPeakBrightness = 165, MinPatchStdDev = 26;
    private static readonly Rect Zone = new(250, 35, 1360, 695);

    public static Target[] Detect(Mat frame, FarmTemplates templates)
    {
        if (templates.Nameplates.Length == 0 || frame.Cols < Zone.Right || frame.Rows < Zone.Bottom) return [];
        using var area = frame.SubMat(Zone.Top, Zone.Bottom, Zone.Left, Zone.Right);
        using var gray = new Mat();
        Cv2.CvtColor(area, gray, ColorConversionCodes.BGR2GRAY);
        var hits = new List<Target>();
        foreach (var (pattern, scale) in templates.Nameplates)
        {
            int patternWidth = pattern.Width, patternHeight = pattern.Height;
            if (patternWidth >= gray.Cols || patternHeight >= gray.Rows) continue;
            using var scores = new Mat();
            Cv2.MatchTemplate(gray, pattern, scores, TemplateMatchModes.CCoeffNormed);
            using var work = scores.Clone();
            for (int attempt = 0; attempt < 4; attempt++)
            {
                Cv2.MinMaxLoc(work, out _, out double peak, out _, out Point at);
                if (double.IsNaN(peak) || peak < MatchThreshold) break;
                using var patch = gray.SubMat(at.Y, at.Y + patternHeight, at.X, at.X + patternWidth);
                Cv2.MinMaxLoc(patch, out _, out double brightness, out _, out _);
                Cv2.MeanStdDev(patch, out _, out Scalar deviation);
                if (brightness >= MinPeakBrightness && deviation.Val0 >= MinPatchStdDev)
                {
                    int width = (int)Math.Round(patternWidth * 2.6), height = (int)Math.Round(patternHeight * 1.4);
                    hits.Add(new(Zone.Left + at.X + width / 2, Zone.Top + at.Y + height / 2, peak, scale, width, Height: height));
                }
                Cv2.Circle(work, at, Math.Max(patternWidth, patternHeight), Scalar.All(0.0), -1);
            }
        }
        // The best-scoring plate of a cluster wins. What remains is listed from the screen centre outwards.
        var kept = new List<Target>();
        foreach (var hit in hits.OrderByDescending(hit => hit.Score))
            if (!kept.Any(other => Math.Abs(other.CenterX - hit.CenterX) < 60 && Math.Abs(other.CenterY - hit.CenterY) < 40))
                kept.Add(hit);
        return [.. kept.OrderBy(hit => Math.Abs(hit.CenterX - 960))];
    }
}

// The paw is independent of language. Never substitute a generic interact prompt.
internal static class BreakPrompt
{
    public static Mat Ink(Mat image)
    {
        using var hsv = new Mat();
        Cv2.CvtColor(image, hsv, ColorConversionCodes.BGR2HSV);
        var ink = new Mat();
        Cv2.InRange(hsv, new Scalar(0, 0, 190), new Scalar(180, 95, 255), ink);
        return ink;
    }

    public static bool Visible(Mat frame, FarmTemplates templates) => Find(frame, templates).HasValue;

    internal static Rect? Find(Mat frame, FarmTemplates templates)
    {
        if (templates.BreakInk is not { } ink || templates.BreakEdge is not { } edge) return null;
        using var area = frame.SubMat(380, 625, 960, 1410);
        using var white = Ink(area);
        using var scores = new Mat();
        if (Cv2.CountNonZero(white) >= 35)
        {
            Cv2.MatchTemplate(white, ink, scores, TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(scores, out _, out double peak, out _, out Point at);
            if (peak >= .42) return new(960 + at.X, 380 + at.Y, ink.Width, ink.Height);
        }
        using var edges = ComboLabel.Edges(area);
        Cv2.MatchTemplate(edges, edge, scores, TemplateMatchModes.CCoeffNormed);
        Cv2.MinMaxLoc(scores, out _, out double gradient, out _, out Point best);
        return gradient >= .38 ? new Rect(960 + best.X, 380 + best.Y, edge.Width, edge.Height) : null;
    }
}

/// <summary>The combo counter beside the centre of the screen: the sign that the party is fighting.</summary>
internal static class ComboLabel
{
    public const double Score = 0.62, EdgeScore = 0.45, InkScore = 0.42;

    /// <summary>One where the label shows its golden-white glyphs (H 10..36, S 50..210, V 195..255), else zero.</summary>
    public static unsafe Mat Ink(Mat colour)
    {
        using var hsv = new Mat();
        Cv2.CvtColor(colour, hsv, ColorConversionCodes.BGR2HSV);
        var ink = new Mat(hsv.Size(), MatType.CV_32FC1, Scalar.All(0));
        int height = hsv.Height, width = hsv.Width;
        for (int y = 0; y < height; y++)
        {
            var row = (Vec3b*)hsv.Ptr(y);
            var target = (float*)ink.Ptr(y);
            for (int x = 0; x < width; x++, row++, target++)
                if (row->Item0 is >= 10 and <= 36 && row->Item1 is >= 50 and <= 210 && row->Item2 >= 195) *target = 1;
        }
        return ink;
    }

    /// <summary>Sobel gradient magnitude of the grey image. It keeps the outlines of the digits.</summary>
    public static Mat Edges(Mat colour)
    {
        using var gray = new Mat();
        Cv2.CvtColor(colour, gray, ColorConversionCodes.BGR2GRAY);
        using var horizontal = new Mat();
        using var vertical = new Mat();
        Cv2.Sobel(gray, horizontal, MatType.CV_32F, 1, 0, 3);
        Cv2.Sobel(gray, vertical, MatType.CV_32F, 0, 1, 3);
        var edges = new Mat();
        Cv2.Magnitude(horizontal, vertical, edges);
        return edges;
    }

    public static bool Visible(Mat frame, FarmTemplates templates) => Find(frame, templates).HasValue;

    internal static Rect? Find(Mat frame, FarmTemplates templates)
    {
        if (templates.ComboEdge is not { } edges || templates.ComboInk is not { } ink) return null;
        if (frame.Cols < 640 || frame.Rows < 360) return null;
        // The counter sits in a band left of the centre, just below the top third of the screen.
        using var band = frame.SubMat((int)(frame.Rows * .28), (int)(frame.Rows * .40),
            (int)(frame.Cols * .19), (int)(frame.Cols * .33));
        if (band.Rows <= edges.Height + 2 || band.Cols <= edges.Width + 2) return null;
        using var bandEdges = Edges(band);
        using var bandInk = Ink(band);
        using var edgeScores = new Mat();
        using var inkScores = new Mat();
        Cv2.MatchTemplate(bandEdges, edges, edgeScores, TemplateMatchModes.CCoeffNormed);
        Cv2.MatchTemplate(bandInk, ink, inkScores, TemplateMatchModes.CCoeffNormed);
        using var combined = new Mat();
        Cv2.AddWeighted(edgeScores, 0.55, inkScores, 0.45, 0, combined);
        Cv2.MinMaxLoc(combined, out _, out double peak, out _, out Point at);
        return peak >= Score && edgeScores.Get<float>(at.Y, at.X) >= EdgeScore && inkScores.Get<float>(at.Y, at.X) >= InkScore
            ? new Rect((int)(frame.Cols * .19) + at.X, (int)(frame.Rows * .28) + at.Y, edges.Width, edges.Height) : null;
    }
}

/// <summary>
/// Health bars above mobs. A short red remainder still has a rectangular gradient;
/// a dark patch next to red clothing is not evidence of an empty health slot.
/// </summary>
internal static class EnemyBars
{
    public static Target[] Detect(Mat frame, List<Target>? tracks = null)
    {
        int width = frame.Cols, height = frame.Rows;
        if (width < 640 || height < 360) return [];
        // The bottom strip only holds the party's own HUD.
        using var area = frame.SubMat(0, (int)Math.Round(height * 0.88), 0, width);
        Cv2.Split(area, out Mat[] channel);
        try
        {
            using var redMinusGreen = new Mat();
            Cv2.Subtract(channel[2], channel[1], redMinusGreen, null, MatType.CV_16S);
            using var colourSpread = new Mat();
            Cv2.Absdiff(channel[0], channel[1], colourSpread);
            using var bar = new Mat();
            using var limit = new Mat();
            Cv2.InRange(redMinusGreen, Scalar.All(52), Scalar.All(short.MaxValue), bar);
            Cv2.InRange(channel[2], Scalar.All(182), Scalar.All(255), limit);
            Cv2.BitwiseAnd(bar, limit, bar);
            Cv2.InRange(colourSpread, Scalar.All(0), Scalar.All(24), limit);
            Cv2.BitwiseAnd(bar, limit, bar);
            using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(5, 1));
            Cv2.MorphologyEx(bar, bar, MorphTypes.Close, kernel);
            Cv2.FindContours(bar, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
            var hits = new List<Target>();
            foreach (var contour in contours)
                if (Read(contour, area, channel[1], channel[2], redMinusGreen, width, height) is { } hit) hits.Add(hit);
            ReadSlivers(area, channel[1], height, hits, tracks);
            return [.. hits.OrderBy(hit => Math.Abs(hit.CenterX - width * 0.5)).ThenByDescending(hit => hit.Width)];
        }
        finally
        {
            foreach (Mat part in channel) part.Dispose();
        }
    }

    // A 1-5 px fill is too narrow for a contour-area test. Start with the
    // long reflection along the empty track instead. Sample every third column
    // and bridge one gap from a highlight or the centre of the elite frame.
    private static unsafe void ReadSlivers(Mat area, Mat green, int frameHeight, List<Target> hits, List<Target>? tracks)
    {
        int width = area.Width, height = area.Height;
        for (int y = 110; y < height - 34; y++)
        {
            byte* top = (byte*)green.Ptr(y - 2), row = (byte*)green.Ptr(y), lower = (byte*)green.Ptr(y + 4);
            int left = 0, right = 0, count = 0;
            for (int x = 30; x < width - 30; x += 3)
            {
                int g = row[x];
                if (g >= 112 && g - top[x] > 22 && g - lower[x] > 26)
                {
                    if (count++ == 0) left = x;
                    right = x;
                    continue;
                }
                if (count == 0 || x - right < 6) continue;
                int length = right - left + 3;
                if (length is >= 66 and <= 330 && count * 4 >= length &&
                    !InHud((left + right) * .5, y, width, frameHeight))
                {
                    if (ReadSlot(area, left, y, length) is { } slot)
                    {
                        if (!hits.Any(t => Math.Abs(t.CenterY - slot.CenterY) <= slot.Height &&
                            Math.Abs(t.CenterX - t.TotalWidth * .5 - (slot.CenterX - slot.TotalWidth * .5)) < 12))
                            hits.Add(slot);
                    }
                    else if (tracks != null && ReadTrack(area, left, y, length) is { } track)
                        tracks.Add(track);
                }
                count = 0;
            }
        }
    }

    // The rounded cap can remove the entire red column. A bright top and
    // recessed, translucent bottom are useful ONLY with a previous locked
    // low bar. These candidates never enter the list of visible enemies.
    internal static Target? ReadTrack(Mat area, int x, int y, int length)
    {
        int h = Math.Clamp((int)Math.Round(length / 24d), 4, 14);
        int edges = 0;
        for (int i = 1; i <= 10; i++)
        {
            int col = x + length * i / 11;
            var top = area.At<Vec3b>(y, col);
            var bottom = area.At<Vec3b>(y + h - 2, col);
            if (bottom.Item2 >= 170 && bottom.Item2 - bottom.Item1 >= 70) return null;
            if (top.Item1 - area.At<Vec3b>(y - 2, col).Item1 > 22 &&
                top.Item1 - bottom.Item1 > 32 &&
                area.At<Vec3b>(y + h + 1, col).Item1 - bottom.Item1 >= 8) edges++;
        }
        return edges >= 7 ? new(x + length * .5, y + h * .5, 1, 1, 0, length, Height: h) : null;
    }

    private static Target? ReadSlot(Mat area, int x, int y, int length)
    {
        int h = Math.Clamp((int)Math.Round(length / 24d), 4, 14);
        // Full bars reflect light too. The interior of an empty slot must
        // fall back to the background below the reflection, not solid red.
        for (int i = 1; i <= 3; i++)
        {
            var inside = area.At<Vec3b>(y + h - 2, x + length * i / 4);
            if (inside.Item2 >= 170 && inside.Item2 - inside.Item1 >= 70) return null;
        }
        // The highlight may begin one row below the top of the actual fill.
        int first = -1, last = -1;
        for (int col = x - 8; col <= x + 6; col++)
        {
            var upper = area.At<Vec3b>(y, col);
            var lower = area.At<Vec3b>(y + h - 2, col);
            if (upper.Item2 < 190 || upper.Item1 - lower.Item1 < 32 || lower.Item2 < 170 ||
                lower.Item2 - lower.Item1 < 100 || lower.Item2 - lower.Item0 < 90) continue;
            if (first < 0) first = col;
            last = col;
        }
        if (first >= 0)
        {
            int fill = last - first + 1;
            if (fill >= 6 || !DeepRed(area, new Rect(first, y, fill, h))) return null;
            return new((first + x + length) * .5, y + h * .5, 1, 1, fill, x + length - first, Height: h);
        }

        // Even the last coloured column can vanish under scaling. The two
        // red end caps and the thin stagger gauge still identify an elite.
        if (!RedCap(x - h) || !RedCap(x + length + h)) return null;
        for (int dy = 2 * h - 3; dy <= 2 * h + 2; dy++)
        {
            int bright = 0;
            for (int i = 1; i <= 12; i++)
            {
                int col = x + length * i / 13;
                var p = area.At<Vec3b>(y + dy, col);
                if (p.Item2 > 205 && p.Item1 > 185 && p.Item0 > 150 &&
                    p.Item1 - area.At<Vec3b>(y + dy + 3, col).Item1 > 45) bright++;
            }
            if (bright >= 4) return new(x + length * .5, y + h * .5, 1, 1, 0, length, Height: h);
        }
        return null;

        bool RedCap(int center)
        {
            int red = 0;
            for (int col = center - h; col <= center + h; col++)
            {
                var c = area.At<Vec3b>(y + h / 2, col);
                if (c.Item2 >= 140 && c.Item2 - c.Item1 >= 48 && c.Item2 - c.Item0 >= 12) red++;
            }
            return red >= 2;
        }
    }

    private static Target? Read(Point[] contour, Mat area, Mat green, Mat red, Mat redMinusGreen, int width, int height)
    {
        var box = Cv2.BoundingRect(contour);
        if (box.Height is < 3 or > 22 || box.Width < 6) return null;
        bool remainder = box.Width < 24;
        double aspect = (double)box.Width / box.Height;
        if (aspect < (remainder ? .55 : 2.8)) return null;
        using var points = InputArray.Create(contour);
        double fill = Cv2.ContourArea(points) / (double)(box.Width * box.Height);
        if (fill < .58) return null;
        // Pink on top, red at the bottom. A plain red shape fails this.
        int band = Math.Max(1, box.Height / 3);
        var top = new Rect(box.X, box.Y, box.Width, band);
        var bottom = new Rect(box.X, box.Bottom - band, box.Width, band);
        double bottomGreen = Mean(green, bottom);
        // Thin distant bars lose contrast during scaling. Their long rectangle is
        // already distinctive. Only a short remnant needs the deeper red test.
        if (Mean(green, top) - bottomGreen < (remainder ? 42 : 30) ||
            Mean(red, top) < (remainder ? 195 : 200) ||
            remainder && (bottomGreen > 108 || !DeepRed(area, box))) return null;
        double inside = Mean(redMinusGreen, box);
        double above = box.Y >= 3 ? inside - Mean(redMinusGreen, new Rect(box.X, box.Y - 3, box.Width, 2)) : 0;
        double below = box.Bottom + 3 <= area.Rows ?
            inside - Mean(redMinusGreen, new Rect(box.X, box.Bottom + 1, box.Width, 2)) : 0;
        if (Math.Max(above, below) < (remainder ? 24 : 26)) return null;

        // Bar height gives the full slot length: 10 px bars fill 236 px slots, 5 px bars 127 px ones.
        bool boss = box.X >= 0.28 * width && box.X <= 0.65 * width && box.Y >= 0.04 * height && box.Y <= 0.14 * height &&
            box.Width >= 0.18 * width && box.Height >= 12 && aspect >= 10 && fill >= 0.70;
        int total = boss ? Math.Max(box.Width, (int)Math.Round(0.30 * width)) : FarmGuard.SlotWidth(box.Width, box.Height);
        double centerX = box.X + total * 0.5, centerY = box.Y + box.Height * 0.5;
        return InHud(centerX, centerY, width, height) ? null : new(centerX, centerY, 1, 1, box.Width, total, boss, box.Height);
    }

    private static double Mean(Mat image, Rect area)
    {
        using var part = new Mat(image, area);
        return Cv2.Mean(part).Val0;
    }

    // Count the deep red fraction and both upper tails in one pass over the candidate.
    // The two 10% tests approximate v92's R-G and R-B 90th percentile comparisons.
    private static unsafe bool DeepRed(Mat area, Rect box)
    {
        int deep = 0, greenGap = 0, blueGap = 0;
        int n = box.Width * box.Height;
        for (int y = box.Top; y < box.Bottom; y++)
        {
            byte* p = (byte*)area.Ptr(y) + box.Left * 3;
            for (int x = 0; x < box.Width; x++, p += 3)
            {
                int rg = p[2] - p[1], rb = p[2] - p[0];
                if (rg >= 115) greenGap++;
                if (rb >= 105) blueGap++;
                if (p[2] >= 175 && rg >= 105 && rb >= 95) deep++;
            }
        }
        return deep * 5 >= n && greenGap * 10 >= n && blueGap * 10 >= n;
    }

    /// <summary>The fixed HUD around the view: minimap, quest list, top buttons, party, chat, own bar, skills.</summary>
    private static bool InHud(double x, double y, int width, int height) =>
        x < width * 0.145 && y < height * 0.235 ||
        x <= width * (90.0 / 1920) && height * (220.0 / 1080) <= y && y <= height * (380.0 / 1080) ||
        x > width * 0.650 && y < height * 0.110 ||
        x > width * 0.860 && y < height * 0.480 ||
        x < width * 0.220 && y > height * 0.840 ||
        width * 0.250 < x && x < width * 0.750 && y > height * 0.875 ||
        x > width * 0.780 && y > height * 0.800;
}
