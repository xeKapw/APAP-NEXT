using Apap.Games.AzurPromilia.Vision;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void OverlayStillnessChecks()
    {
        var still = new OverlayStillness();
        byte[] grid = new byte[128 * 72 * 4];
        bool Ready(long now) => still.Ready(grid, 128, 72, 128 * 4, now);
        Check(!Ready(0) && !Ready(49) && still.Due(50) && Ready(50), "still map settles without another capture");
        Array.Fill(grid, (byte)100, 0, 32 * 4);
        Check(Ready(250), "local icon animation does not blank the map");
        Array.Fill(grid, (byte)80);
        Check(!Ready(300), "motion revokes the anchor");
        Array.Fill(grid, (byte)120);
        Check(!Ready(340) && !Ready(389) && Ready(390), "continued motion restarts settling");
        still.Reset();
        Check(!Ready(900), "focus or geometry change requires a new stable sample");
        Check(!OverlayStillness.FreshAfterGesture(2000, long.MaxValue), "held drag suppresses new pins");
        Check(!OverlayStillness.FreshAfterGesture(1999, 2150) && OverlayStillness.FreshAfterGesture(2001, 2150),
            "late PrintWindow response before release cannot restore the old map");
        Check(!OverlayStillness.FreshAfterGesture(2001, 2250), "next wheel step invalidates an earlier capture");
    }
}
