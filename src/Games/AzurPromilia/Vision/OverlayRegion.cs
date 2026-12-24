using Apap.Core;

namespace Apap.Games.AzurPromilia.Vision;

internal static class OverlayRegion
{
    // Called only while a teleport is outstanding. Loading artwork can also
    // trigger the generic panel shape test. Named overlays retain their owners.
    internal static bool LoadingView(string page, string? overlay, bool minimap, bool danger) =>
        !danger && !minimap && (overlay == null && page is "ap.unknown" or "ap.loading" or "ap.world" ||
            page == "ap.unknown" && overlay == "ap.unknown");

    internal static bool Overview(IEnumerable<string> hits) =>
        hits.Contains("worldTitle") && !hits.Contains("mapSwitch") && !hits.Contains("adventureMap") &&
        !hits.Contains("teleport") && !hits.Contains("danger");

    internal static string? Card(IEnumerable<string> hits, string target)
    {
        if (!Overview(hits)) return null;
        string? card = target switch { "felis" => "felisCard", "sprout-valley" => "sproutCard", _ => null };
        if (card != null && hits.Contains(card)) return card;
        // Older OCR profiles expose both labels without separate card keys.
        return card != null && hits.Contains("mapName.felis") && hits.Contains("mapName.sprout-valley")
            ? "mapName." + target : null;
    }

    internal static PixelRect? RetryLabel(IEnumerable<TextHit> lines, PixelRect area, string[] names)
    {
        PixelRect? found = null;
        foreach (var line in lines)
        {
            if (!area.Contains(line.Bounds.Center) || line.Score < .65) continue;
            string text = line.Text;
            if (!names.Any(name => text == name || name.Length >= 4 && text.Length == name.Length &&
                DepartureCheck.Names(text, name))) continue;
            if (found != null) return null;
            found = line.Bounds;
        }
        return found;
    }

    internal static bool WrongRegion(IEnumerable<string> hits, string target) =>
        hits.Contains("mapSwitch") && !hits.Contains("danger") && Read(hits, false) is { Length: > 0 } current &&
        target is "felis" or "sprout-valley" && current != target;

    // The world overview also reports mapName.* for its clickable cards, not the current region.
    // Null means no regional layer. Empty means the terrain must identify the region.
    internal static string? Read(IEnumerable<string> hits, bool teleport)
    {
        if (!hits.Contains("mapSwitch") && !teleport &&
            (hits.Contains("worldTitle") || hits.Contains("sproutCard") || hits.Contains("felisCard"))) return null;
        bool sprout = hits.Contains("mapName.sprout-valley"), felis = hits.Contains("mapName.felis");
        if (sprout && felis) return null;
        return sprout ? "sprout-valley" : felis ? "felis" : "";
    }
}
