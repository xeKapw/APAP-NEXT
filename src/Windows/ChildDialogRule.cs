namespace Apap.Windows;

internal static class ChildDialogRule
{
    private static readonly Dictionary<string, string[]> Words = LoadWords();

    private static Dictionary<string, string[]> LoadWords()
    {
        using var data = typeof(ChildDialogRule).Assembly.GetManifestResourceStream("ChildDialogWords.json")!;
        return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string[]>>(data)!;
    }

    internal static bool Title(string title) => Words["titles"].Contains(title);
    internal static bool Button(string text) => Words["buttons"].Contains(text);
    internal static bool Accept(int buttons, bool ok, bool code) => buttons == 1 && ok && code;
}
