using Apap.Core;

namespace Apap.Games.AzurPromilia.Vision;

public sealed record InteractionRow(string Text, PixelRect Bounds, bool Node = false, bool Other = false, bool Generic = false);

public static class InteractionRows
{
    // OCR can split the keycap, name and suffix. Join only fragments on the same baseline.
    public static TextHit[] Lines(IEnumerable<TextHit> words, PixelRect area)
    {
        List<TextHit> lines = [];
        var wordsByY = words.Where(w => area.Contains(w.Bounds.Center) && !string.IsNullOrWhiteSpace(w.Text))
            .OrderBy(w => w.Bounds.Center.Y).ToArray();
        for (int i = 0; i < wordsByY.Length;)
        {
            var first = wordsByY[i].Bounds;
            int start = i++;
            while (i < wordsByY.Length && wordsByY[i].Bounds.Center.Y - first.Center.Y <= first.Height / 2) i++;
            var row = wordsByY[start..i].OrderBy(w => w.Bounds.X).ToArray();
            for (int j = 0; j < row.Length;)
            {
                int left = j++;
                while (j < row.Length && row[j].Bounds.X - row[j - 1].Bounds.Right <= first.Height) j++;
                var group = row[left..j];
                int x = group[0].Bounds.X, y = group.Min(w => w.Bounds.Y);
                var bounds = new PixelRect(x, y, group.Max(w => w.Bounds.Right) - x, group.Max(w => w.Bounds.Bottom) - y);
                lines.Add(new(TextMatch.Compact(string.Concat(group.Select(w => w.Text))), bounds.Intersect(area),
                    group.Min(w => w.Score)));
            }
        }
        return [.. lines];
    }

    public static InteractionRow? Node(InteractionRow[] rows, string? name, bool knownOverlap)
    {
        if (rows.Length == 0) return null;
        var target = ChineseText.Simplify(TextMatch.Compact(name ?? ""));
        if (!knownOverlap && !MultipleLines(rows)) return null;
        var candidates = rows.Where(r => !r.Other).ToArray();
        var named = candidates.Where(r => r.Node && target.Length > 0 &&
            ChineseText.Simplify(r.Text).Contains(target, StringComparison.Ordinal)).ToArray();
        if (named.Length > 0) return named.Length == 1 ? named[0] : null;
        var generic = candidates.Where(r => r.Generic).ToArray();
        if (generic.Length > 0) return generic.Length == 1 && !candidates.Any(r => r.Node && !r.Generic) ? generic[0] : null;
        if (target.Length == 0) return null;
        static string Name(string text) => new(ChineseText.Simplify(text).Where(char.IsLetterOrDigit).ToArray());
        var matches = candidates.Where(r => Name(r.Text) == target).ToArray();
        if (candidates.All(r => !r.Node) && matches.Length == 1 && (knownOverlap || rows.Any(r => r.Other)))
            return matches[0];
        if (!knownOverlap || target.Length < 4 || matches.Length > 1) return null;
        // Require a separate menu entry or a node suffix for a single missing/misread character.
        bool list = rows.Any(r => r.Other) && MultipleLines(rows);
        var near = candidates.Where(r =>
        {
            var text = Name(r.Text);
            if (r.Node) text = text[..Math.Min(text.Length, target.Length)];
            else if (!list || candidates.Any(c => c.Node)) return false;
            if (text.Length == target.Length) return text.Zip(target).Count(p => p.First != p.Second) == 1;
            return text.Length == target.Length - 1 &&
                Enumerable.Range(0, target.Length).Any(i => target.Remove(i, 1) == text);
        }).ToArray();
        return near.Length == 1 ? near[0] : null;
    }

    private static bool MultipleLines(InteractionRow[] rows) => rows.Length > 1 &&
        rows.Any(r => Math.Abs(rows[0].Bounds.Center.Y - r.Bounds.Center.Y) > rows[0].Bounds.Height / 2);

    public static bool CanScroll(InteractionRow[] rows) =>
        MultipleLines(rows) && rows.Any(row => row.Other) && !rows.Any(row => row.Node);
}
