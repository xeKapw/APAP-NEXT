using Apap.Core;

namespace Apap.Games.AzurPromilia.Vision;

public readonly record struct BossReading(int Dots, double? Ratio);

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
    public static BossReading? Read(Frame frame)
    {
        var rect = frame.Content;
        if (rect.Width < 640 || rect.Height < 360) return null;
        int X(int x) => rect.X + (int)Math.Round(rect.Width * (x / 1920d));
        int Y(int y) => rect.Y + (int)Math.Round(rect.Height * (y / 1080d));
        int left = X(651), right = X(1271), top = Y(92), end = Y(103);
        int width = right - left, height = end - top;
        int redColumns = 0, start = -1, last = -1, track = 0, white = 0;
        int breakTop = Y(116), breakEnd = Math.Max(breakTop + 1, Y(121));
        var pixels = frame.Pixels;
        for (int x = left; x < right; x++)
        {
            int red = 0, dark = 0;
            for (int y = top; y < end; y++)
            {
                int i = y * frame.Stride + x * 4;
                int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
                if (r >= 165 && r - g >= 42 && r - b >= 30) red++;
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

        int dots = (Pip(1221) ? 1 : 0) + (Pip(1241) ? 1 : 0) + (Pip(1261) ? 1 : 0);
        bool anchored = start >= 0 && start - left < Math.Max(10, width * .12)
            && redColumns >= (last - start + 1) * .8;
        bool regular = anchored && redColumns >= Math.Max(12, width * .03)
            && track >= width * .60 && white >= width * .05;
        if (!regular && dots < 2 && !(dots == 1 && (white >= 6 || anchored && redColumns >= 2)))
            return null;
        double? ratio = anchored && redColumns >= 2 ? (last - left + 1d) / width : null;
        return new BossReading(dots, ratio);
    }
}
