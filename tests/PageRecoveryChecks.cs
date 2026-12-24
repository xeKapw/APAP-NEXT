using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void CheckPageRecovery()
    {
        var recovery = new PageRecovery();
        recovery.Begin(100, 7);
        Check(recovery.Waiting(300, 7), "duplicate capture after loss");
        Check(!recovery.Waiting(350, 8), "fresh frame resumes observation");
        recovery.Begin(500, 9);
        Check(!recovery.Waiting(1700, 9), "static window cannot hang recovery");
        var pixels = new byte[1280 * 180];
        Array.Fill(pixels, (byte)255, 175 * 1280, 5 * 1280);
        Check(PageRecovery.Black(pixels, 1280, new(0, 0, 320, 180)), "black transition with bottom HUD");
        Array.Fill(pixels, (byte)64, 80 * 1280, 20 * 1280);
        Check(!PageRecovery.Black(pixels, 1280, new(0, 0, 320, 180)), "visible page content");
    }
}
