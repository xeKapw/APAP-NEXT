using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Plugins.JapaneseClient;

public static partial class JapaneseClient
{
    public static ReadChestLabels ChestRules(string content)
    {
        var words = JsonFile.Read<ChestWords>(Path.Combine(content, "games", GameLibrary.GameId,
            "visual", Locale, "daily-chests.json"));
        if (words.Prompts is not { Length: > 0 } || words.Essence is not { Length: > 0 } ||
            string.IsNullOrWhiteSpace(words.Currency)) throw new DataError("jp.resources");
        return words.ReadAsync;
    }

    public static Settings Defaults(Settings current) => current with
    {
        GameLocale = Locale, OcrEngine = "onnx", GameExe = "", LauncherExe = "", AutoRestart = false,
        Device = current.Device with { ProcessName = "AzurPromiliaJP", WindowId = 0 }
    };
}
