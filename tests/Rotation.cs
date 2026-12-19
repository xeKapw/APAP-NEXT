using Apap.Games.AzurPromilia;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void PartyRotation()
    {
        Check(PatrolRotation.NormalizeKeys(" 4，1, 1\u30002 0,X") == "4,1,2", "ordered valid party slots");
        Check(PatrolRotation.NormalizeKeys("1,1") == "1,2,3", "single slot cannot rotate");
        Check(PatrolRotation.NormalizeSeconds(.1) == 1.8 && PatrolRotation.NormalizeSeconds(20) == 12,
            "rotation interval limits");
        var rotation = new PatrolRotation(true, 3, "4,2");
        Check(rotation.Next(100, 4)?.Key == "4" && rotation.Next(3099, 5) == null, "party interval");
        Check(rotation.Next(3200, 4) == null && rotation.Next(20000, 6)?.Key == "2" &&
              rotation.Next(20001, 7) == null && rotation.Next(23000, 8)?.Key == "4", "no duplicate observation or catch-up burst");
    }
}
