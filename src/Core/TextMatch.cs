using Microsoft.VisualBasic;
using System.Text;

namespace Apap.Core;

public static class ChineseText
{
    // StrConv checks that the Chinese code page is available even for Unicode input.
    static ChineseText() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    // Use a fixed LCID rather than the user's Windows display language.
    public static string Simplify(string text) => text.Length == 0 ? text :
        Strings.StrConv(text, VbStrConv.SimplifiedChinese, 0x0804) ?? text;
}

public static class TextMatch
{
    public static bool Accepts(string line, string[] positive, string[]? negative = null, bool exact = false) =>
        Rank(Compact(line), positive, negative, exact) > 0;

    public static string Compact(string line)
    {
        static bool Skip(char c) => char.IsWhiteSpace(c) || char.IsControl(c);
        return line.Any(Skip) ? new string(line.Where(c => !Skip(c)).ToArray()) : line;
    }

    public static int Rank(string text, string[] positive, string[]? negative, bool exact)
    {
        const StringComparison mode = StringComparison.OrdinalIgnoreCase;
        if (text.Length == 0) return 0;
        foreach (string term in negative ?? [])
        {
            string reject = Compact(term);
            if (reject.Length > 0 && text.Contains(reject, mode)) return 0;
        }
        int rank = 0;
        foreach (string term in positive)
        {
            string accept = Compact(term);
            if (text.Equals(accept, mode)) return 2;
            if (!exact && accept.Length > 0 && text.Contains(accept, mode)) rank = 1;
        }
        return rank;
    }
}
