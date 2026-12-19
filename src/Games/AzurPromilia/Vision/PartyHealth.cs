using Apap.Core;

namespace Apap.Games.AzurPromilia.Vision;

internal static class PartyHealth
{
    public static (double First, double Second, double Third) Read(Frame frame) =>
        (ReadSlot(frame, .2436), ReadSlot(frame, .3219), ReadSlot(frame, .4011));

    private static double ReadSlot(Frame frame, double row)
    {
        var rect = frame.Content;
        int left = rect.X + (int)Math.Round(rect.Width * .8778);
        int right = rect.X + (int)Math.Round(rect.Width * .9228);
        int top = rect.Y + (int)Math.Round(rect.Height * row) - 1;
        int end = top + Math.Max(4, (int)Math.Round(rect.Height * .0055));
        var pixels = frame.Pixels;
        int columns = 0;
        for (int x = left; x < right; x++)
        {
            for (int y = top; y < end; y++)
            {
                int i = y * frame.Stride + x * 4;
                int b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
                int max = Math.Max(r, Math.Max(g, b));
                // V >= 220, rounded S <= 35.
                if (max < 220 || 510 * (max - Math.Min(r, Math.Min(g, b))) >= 71 * max) continue;
                columns++;
                break;
            }
        }
        return (double)columns / (right - left);
    }
}
