using Apap.Games.AzurPromilia;

namespace Apap.Plugins.JapaneseClient;

public static partial class JapaneseClient
{
    public static RegionDecision? Navigation(string target)
    {
        if (target is not ("felis" or "sprout-valley")) return null;
        string card = target == "felis" ? "felisCard" : "sproutCard";
        string other = target == "felis" ? "mapName.sprout-valley" : "mapName.felis";
        int opens = 0, picks = 0, misses = 0;
        long? uncertain = null;
        return Decide;

        RegionStep Decide(IEnumerable<string> hits, long now, bool failed)
        {
            bool entry = hits.Contains("mapSwitch");
            bool selector = !entry && !hits.Contains("adventureMap") && hits.Contains("worldTitle");
            bool wanted = hits.Contains("mapName." + target);
            bool wrong = hits.Contains(other);
            if (selector && hits.Contains(card) && wanted)
            {
                uncertain = null;
                return ++picks switch { 1 => RegionStep.Pick, 2 => RegionStep.PickAbove, _ => RegionStep.Review };
            }
            if (!selector && wanted && !wrong)
            {
                uncertain = null;
                opens = picks = misses = 0;
                return RegionStep.Confirmed;
            }
            if (entry && !wanted && (wrong || failed))
            {
                uncertain = null;
                return ++opens <= 2 ? RegionStep.Open : RegionStep.Review;
            }
            // A frame between pages is not evidence that the previous click succeeded.
            if (selector || wrong || (opens > 0 || picks > 0) && !entry)
            {
                uncertain ??= now;
                return now - uncertain >= 4500 ? RegionStep.Review : RegionStep.Wait;
            }
            if (failed) return ++misses >= 2 ? RegionStep.Review : RegionStep.Wait;
            return RegionStep.Register;
        }
    }
}
