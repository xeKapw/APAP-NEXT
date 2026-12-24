using System.Text.Json;
using System.Text.RegularExpressions;

namespace Apap.Games.AzurPromilia.Minigames;

/// <summary>Locale-scoped text rules for the kibo pair screen (migrated from ok-ap assets/lang/kibo_pair.json).</summary>
public sealed class KiboTextRules
{
    public sealed class Zone
    {
        public double X { get; init; }
        public double Y { get; init; }
        public double ToX { get; init; }
        public double ToY { get; init; }
        public string? Pattern { get; init; }
        public Regex? Regex { get; private set; }

        public void Compile()
        {
            Regex = string.IsNullOrEmpty(Pattern) ? null
                : new Regex(Pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
        }
    }

    private sealed class KiboPair
    {
        public Zone? Title { get; init; }
        public Zone? Remaining { get; init; }
        public Zone? Count { get; init; }
    }

    private sealed class Pack
    {
        public KiboPair? KiboPair { get; init; }
    }

    public Zone? Title { get; private init; }
    public Zone? Remaining { get; private init; }
    public Zone? Count { get; private init; }

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.Strict
    };

    public static KiboTextRules? Load(string visualRoot, string locale)
    {
        if (string.IsNullOrEmpty(locale) || locale.Length > 35 ||
            locale.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')) return null;
        string path = Path.Combine(visualRoot, locale, "minigames.json");
        if (!File.Exists(path)) return null;
        try
        {
            var pack = JsonSerializer.Deserialize<Pack>(File.ReadAllBytes(path), Options)?.KiboPair;
            if (pack?.Title == null && pack?.Remaining == null) return null;
            pack.Title?.Compile();
            pack.Remaining?.Compile();
            return new KiboTextRules { Title = pack.Title, Remaining = pack.Remaining, Count = pack.Count };
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
