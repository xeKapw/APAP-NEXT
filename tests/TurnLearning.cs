using Apap.Core;
using Apap.Games.AzurPromilia;
using System.Text.Json;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void CheckTurnLearning()
    {
        var profile = new TurnProfile("GAME", InputChannel.SendInput, 3.2);
        var learning = new TurnCalibration(profile);
        Check(!learning.Observe(120, -30) && !learning.Observe(120, double.NaN) &&
            !learning.Observe(10, 5) && !learning.Observe(120, 2), "ignore invalid angular measurements");
        Check(learning.Observe(180, 30) && learning.Estimate.Learned == null, "one turn is provisional");
        Check(learning.Observe(60, 20) && learning.Estimate.Learned == null, "conflicting turns are not persisted");
        Check(learning.Observe(-126, -21) && learning.Estimate.Learned == 6, "two consistent turns reject the outlier");
        var saved = JsonSerializer.Deserialize<TurnEstimate>(
            JsonSerializer.Serialize(learning.Estimate, JsonFile.Options), JsonFile.Options)!;
        var restored = new TurnCalibration(profile, saved);
        Check(Geometry.TurnPixels(30, restored.PixelsPerDegree) == 180, "first turn after restart uses learned scale");
        Check(!restored.Observe(300, 10) && restored.PixelsPerDegree == 6, "bad frame cannot overwrite learned scale");
        Check(new TurnCalibration(profile with { Initial = 5 }, saved).PixelsPerDegree == 5, "manual override");
        Check(new TurnCalibration(profile with { Channel = InputChannel.PostMessage }, saved).Estimate.Learned == null,
            "input channel change invalidates calibration");
        Check(new TurnCalibration(profile with { Process = "OTHER" }, saved).Estimate.Learned == null,
            "client change invalidates calibration");
        Check(new TurnCalibration(profile, saved with { Learned = 500 }).PixelsPerDegree == profile.Initial,
            "discard out of range calibration");
    }
}
