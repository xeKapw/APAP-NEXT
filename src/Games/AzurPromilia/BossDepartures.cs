using Apap.Core;
using Apap.Games.AzurPromilia.Vision;

namespace Apap.Games.AzurPromilia;

/// <summary>The map pin and the actual flight origin are two different locations.</summary>
internal sealed record BossDeparture(string Name, WorldPoint Pin, WorldPoint Landing, int Samples);

internal sealed record BossDepartures(string MapId, string Revision, double MetersPerPixel, BossDeparture[] Sites,
    string? Locale = null)
{
    // Patch only unedited first-generation imports in memory. The original files and editor hashes stay intact.
    internal Route Resolve(Route route, AtlasInfo atlas)
    {
        if (atlas.Id != MapId || atlas.Revision != Revision || !atlas.HasImage ||
            atlas.MetersPerPixel != MetersPerPixel || route.MapId != MapId || route.MapVersion != atlas.Version ||
            route.Revision != 1 || !route.Flight || route.PreviewOnly || route.Points.Length == 0 ||
            !route.Id.StartsWith($"apap-{MapId}-", StringComparison.Ordinal) ||
            route.Points[0] is not { Kind: WaypointKind.Takeoff, Teleport: null } first || Sites == null)
            return route;

        var options = Sites.Where(s => s != null && !string.IsNullOrWhiteSpace(s.Name) && s.Name.Length <= 64 &&
            s.Samples >= 3 && atlas.Contains(s.Pin) && atlas.Contains(s.Landing) &&
            s.Pin.DistanceTo(first.Position) < .25 && s.Pin.DistanceTo(s.Landing) <= 100 &&
            ChineseText.Simplify(first.Interaction).EndsWith(ChineseText.Simplify(s.Name), StringComparison.Ordinal)).Take(2).ToArray();
        if (options.Length != 1) return route;
        var site = options[0];
        var points = route.Points.ToArray();
        points[0] = first with { X = site.Landing.X, Y = site.Landing.Y, Teleport = site.Pin, BossName = site.Name,
            BossLocale = Locale };
        return route with { Points = points };
    }
}

/// <summary>A free transport button is actionable only on the intended map detail.</summary>
internal static class DepartureCheck
{
    internal static bool Matches(Scene scene, MapFix? view, Pixel center, WorldPoint marker,
        string? bossName, bool selected)
    {
        if (scene.Overlay != "ap.teleport" || scene.Page is not ("ap.map" or "ap.region") ||
            scene.Hits.ContainsKey("danger") || scene.Hits.ContainsKey("transportCost") ||
            view == null || view.Unproject(center).DistanceTo(marker) > 3)
            return false;
        if (string.IsNullOrWhiteSpace(bossName)) return scene.Hits.ContainsKey("teleportTitle");
        // A boss panel doesn't carry a normal node title. Require a fresh pin selection,
        // the destination name, and the actual transport button, never a challenge/track action.
        // OCR may misread one character (e.g. first char) or fuse the portrait icon into the first character at 4K.
        return selected && scene.Hits.ContainsKey("teleport") &&
            LabelMatches(scene.PanelLabels, bossName);
    }

    internal static bool LabelMatches(IReadOnlyList<string> labels, string bossName)
    {
        string target = ChineseText.Simplify(TextMatch.Compact(bossName));
        if (target.Length == 0) return false;
        string? clipped = target.Length >= 3 ? target[1..] : null;
        return labels.Any(label =>
        {
            string text = ChineseText.Simplify(label);
            return Names(text, target) || clipped != null && text.Contains(clipped, StringComparison.Ordinal);
        });
    }

    internal static bool Names(string text, string name)
    {
        int allowed = name.Length >= 3 ? 1 : 0;
        for (int i = 0; i + name.Length <= text.Length; i++)
        {
            int wrong = 0;
            for (int j = 0; j < name.Length && wrong <= allowed; j++)
                if (text[i + j] != name[j]) wrong++;
            if (wrong <= allowed) return true;
        }
        return false;
    }
}
