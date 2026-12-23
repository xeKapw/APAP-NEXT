using Apap.Core;

namespace Apap.Games.AzurPromilia.Vision;

public static class BossBar
{
    public static bool SkillHudVisible(Frame frame)
    {
        var rect = frame.Content;
        if (rect.Width < 640 || rect.Height < 360) return false;
        int left = rect.X + (int)(rect.Width * .84), right = rect.X + (int)(rect.Width * .97);
        int top = rect.Y + (int)(rect.Height * .945), end = rect.Y + (int)(rect.Height * .985);
        int needed = Math.Max(18, (int)(28 * Math.Pow(rect.Height / 1080d, 2)));
        var pixels = frame.Pixels;
        for (int y = top; y < end; y++)
        for (int i = y * frame.Stride + left * 4; i < y * frame.Stride + right * 4; i += 4)
        {
            int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
            int max = Math.Max(r, Math.Max(g, b));
            // Legacy HSV key labels: V >= 200 and rounded S <= 55.
            if (max >= 200 && 510 * (max - Math.Min(r, Math.Min(g, b))) < 111 * max &&
                --needed == 0) return true;
        }
        return false;
    }

    // Fixed top HUD. Coordinates are relative to the captured game content.
    public static BossReading? Read(Frame frame, bool bossSite = false) =>
        Read(frame, bossSite, out _);

    internal static BossReading? Read(Frame frame, bool bossSite, out int pips)
    {
        pips = 0;
        var rect = frame.Content;
        if (rect.Width < 640 || rect.Height < 360) return null;
        int X(int x) => rect.X + (int)Math.Round(rect.Width * (x / 1920d));
        int Y(int y) => rect.Y + (int)Math.Round(rect.Height * (y / 1080d));
        int left = X(BossReading.Left), right = X(BossReading.Right);
        int top = Y(BossReading.Top), end = Y(BossReading.Bottom);
        int width = right - left, height = end - top;
        int redColumns = 0, start = -1, last = -1, track = 0, white = 0;
        int breakTop = Y(BreakTop), breakEnd = Math.Max(breakTop + 1, Y(BreakBottom));
        int thinTop = Y(105), thinEnd = Math.Max(thinTop + 1, Y(107)), thinWhite = 0;
        int minRed = bossSite ? 150 : 165;
        var pixels = frame.Pixels;
        for (int x = left; x < right; x++)
        {
            int red = 0, dark = 0;
            for (int y = top; y < end; y++)
            {
                int i = y * frame.Stride + x * 4;
                int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
                if (r >= minRed && r - g >= 42 && r - b >= 30) red++;
                else
                {
                    int max = Math.Max(r, Math.Max(g,b));
                    if (max <= 145 && max - Math.Min(r, Math.Min(g,b)) <= 55) dark++;
                }
            }
            if (red + dark >= height * .35) track++;
            if (red >= height * .35)
            {
                if (start < 0) start = x;
                last = x;
                redColumns++;
            }
            if (bossSite)
            {
                int light = 0;
                for (int y = thinTop; y < thinEnd; y++)
                {
                    int i = y * frame.Stride + x * 4;
                    if (Math.Min(pixels[i], Math.Min(pixels[i + 1], pixels[i + 2])) >= 180) light++;
                }
                if (light >= (thinEnd - thinTop) * .45) thinWhite++;
            }
            for (int y = breakTop; y < breakEnd; y++)
            {
                int i = y * frame.Stride + x * 4;
                int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
                if (Math.Min(r, Math.Min(g,b)) >= 185 && Math.Max(r, Math.Max(g,b)) - Math.Min(r, Math.Min(g,b)) <= 35)
                {
                    white++;
                    break;
                }
            }
        }
        // Compare each pip with its immediate surround to reject broad red scenery.
        bool Pip(int designX)
        {
            int x0 = X(designX), x1 = X(designX + 12), y0 = Y(66), y1 = Y(77);
            int padX = Math.Max(3, X(4) - rect.X), padY = Math.Max(3, Y(4) - rect.Y);
            int count = 0, surround = 0;
            for (int y = y0 - padY; y < y1 + padY; y++)
            for (int x = x0 - padX; x < x1 + padX; x++)
            {
                int i = y * frame.Stride + x * 4;
                int r = pixels[i + 2];
                if (r < 165 || r - pixels[i + 1] < 48 || r - pixels[i] < 38) continue;
                if (x >= x0 && x < x1 && y >= y0 && y < y1) count++;
                else surround++;
            }
            int area = (x1 - x0) * (y1 - y0);
            int ring = (x1 - x0 + 2 * padX) * (y1 - y0 + 2 * padY) - area;
            double core = (double)count / area, background = (double)surround / ring;
            return core >= .22 && core - background >= .16 &&
                (background <= .16 || white >= width * .05 && HasRim(x0, x1, y0, y1, padX, padY));
        }

        // The last pip can sit over the red fury glow. Check the pale outline on both sides.
        bool HasRim(int x0, int x1, int y0, int y1, int padX, int padY)
        {
            bool leftEdge = false, rightEdge = false;
            for (int y = y0 - padY; y < y1 + padY; y++)
            for (int x = x0 - padX; x < x1 + padX; x++)
            {
                if (x >= x0 + 1 && x < x1 - 1) continue;
                int i = y * frame.Stride + x * 4;
                if (Math.Min(pixels[i], Math.Min(pixels[i + 1], pixels[i + 2])) < 185) continue;
                if (x <= x0) leftEdge = true;
                else rightEdge = true;
            }
            return leftEdge && rightEdge;
        }

        int dots = 0;
        for (int i = 0; i < 3; i++)
            if (Pip(1221 + 20 * i)) { pips |= 1 << i; dots++; }
        bool anchored = start >= 0 && start - left < Math.Max(10, width * .12)
            && redColumns >= (last - start + 1) * .8;
        // A known boss site can have one bar and no pips. The break gauge may
        // be empty, so it only corroborates a sliver, never gates a regular fill.
        bool regular = anchored && redColumns >= Math.Max(12, width * .03)
            && (bossSite || track >= width * .60 && white >= width * .05);
        bool sliver = bossSite && anchored && redColumns >= 2 && track >= width * .60 &&
            (thinWhite >= 6 || white >= width * .05);
        bool pip = dots == 1 && (white >= 6 || anchored && redColumns >= 2 ||
            bossSite && (thinWhite >= 6 || track >= width * .30));
        if (!regular && !sliver && dots < 2 && !pip)
            return null;
        double? ratio = anchored && redColumns >= 2 ? (last - left + 1d) / width : null;
        return new BossReading(dots, ratio);
    }

    internal const int BreakTop = 116, BreakBottom = 121;

    // Diagnostic only. The two ornaments interrupt the fill. Track the end
    // of the left-aligned strip, ignoring isolated highlights beyond it.
    internal static double BreakRatio(Frame frame, PixelRect slot)
    {
        int end = 0, run = 0;
        int gap = Math.Max(3, (int)Math.Round(slot.Width * .035));
        int needed = Math.Max(2, slot.Width / 150);
        var pixels = frame.Pixels;
        for (int x = 0; x < slot.Width && x - end <= gap; x++)
        {
            int bright = 0;
            for (int y = slot.Y; y < slot.Bottom; y++)
            {
                int i = y * frame.Stride + (slot.X + x) * 4;
                int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
                int min = Math.Min(r, Math.Min(g, b));
                if (min >= 185 && Math.Max(r, Math.Max(g, b)) - min <= 35) bright++;
            }
            run = bright * 2 >= slot.Height ? run + 1 : 0;
            if (run >= needed) end = x + 1;
        }
        return slot.Width == 0 ? 0 : (double)end / slot.Width;
    }
}
