using Apap.Core;

namespace Apap.Games.AzurPromilia;

public static class HomeHarvest
{
    public enum ReturnAction { Escape, Arrived, Stop }

    public static ReturnAction ReturnStep(string page, string? overlay, int escapes, bool toWorld = false)
    {
        if (page == (toWorld ? "ap.world" : "ap.menu") && overlay == null) return ReturnAction.Arrived;
        return escapes >= (toWorld ? 10 : 6) ? ReturnAction.Stop : ReturnAction.Escape;
    }

    // Basket centres in the 1920x1080 game content, excluding the window frame.
    public static Pixel Basket(PixelRect content, bool ranch)
    {
        double scale = content.Height / 1080.0;
        return new(ranch ? content.Right - (int)Math.Round(255 * scale) : content.X + (int)Math.Round(381 * scale),
            content.Bottom - (int)Math.Round((ranch ? 205 : 349) * scale));
    }
}
