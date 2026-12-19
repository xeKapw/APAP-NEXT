namespace Apap.Games.AzurPromilia.Vision;

internal static class OverlayRegion
{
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
