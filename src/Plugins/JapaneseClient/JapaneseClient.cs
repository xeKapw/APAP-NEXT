using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Plugins.JapaneseClient;

// A client profile, never a second navigation engine or a schedulable job.
public static partial class JapaneseClient
{
    public const string Version = "0.2.0";
    public const string Locale = "ja-JP";

    public static string BossName(string source, IReadOnlyDictionary<string, string> names)
    {
        if (!names.TryGetValue(ChineseText.Simplify(TextMatch.Compact(source)), out var name) || string.IsNullOrWhiteSpace(name))
            throw new DataError("jp.bossUnknown");
        return name;
    }

    // Keep imported and built-in routes portable: translate only the execution copy.
    public static Route ForPatrol(Route route, IReadOnlyDictionary<string, string> names)
    {
        var first = route.Points[0];
        if (string.IsNullOrEmpty(first.BossName) || route.ClientLocale == Locale) return route;
        var name = BossName(first.BossName, names);
        var points = route.Points.ToArray();
        points[0] = first with { BossName = name, BossLocale = Locale };
        return route with { Points = points };
    }
}
