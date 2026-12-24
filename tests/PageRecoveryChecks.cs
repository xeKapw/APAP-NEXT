using Apap.Core;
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
        using var frame = new Frame(1, 1, 1, 320, 180, 1280, new byte[1280 * 180],
            new(0, 0, 320, 180), CaptureMode.Wgc, pooled: false);
        Array.Fill(frame.Pixels, (byte)255, 175 * 1280, 5 * 1280);
        Check(PageRecovery.Black(frame), "black transition with bottom HUD");
        Array.Fill(frame.Pixels, (byte)64, 80 * 1280, 20 * 1280);
        Check(!PageRecovery.Black(frame), "visible page content");
    }
}
