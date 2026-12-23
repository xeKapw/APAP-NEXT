using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Plugins.JapaneseClient;

internal sealed record ChestWords(string[] Prompts, string Currency, string[] Essence)
{
    internal bool IsPrompt(string text) => Prompts.Contains(TextMatch.Compact(text));

    internal ChestLabels Parse(bool prompt, IReadOnlyList<TextHit> rewards)
    {
        List<TextHit> amounts = [];
        bool essence = false;
        foreach (var hit in rewards)
        {
            string text = TextMatch.Compact(hit.Text);
            if (Essence.Contains(text)) essence = true;
            if (text.StartsWith(Currency, StringComparison.Ordinal))
                amounts.Add(hit with { Text = text[Currency.Length..] });
        }
        return new(prompt, essence, [.. amounts]);
    }

    internal async ValueTask<ChestLabels> ReadAsync(Frame frame, ReadText read, bool hasPrompt, CancellationToken token)
    {
        // Interaction is centred on the viewport; the loot feed stays against the left edge.
        int Px(int value) => (int)Math.Round(value * frame.Height / 1035d);
        async ValueTask<IReadOnlyList<TextHit>> Scan(PixelRect area)
        {
            token.ThrowIfCancellationRequested();
            var box = area.Intersect(frame.Content);
            if (box.Width < 2 || box.Height < 2) return [];
            return await read(frame, box, JapaneseClient.Locale, token).ConfigureAwait(false);
        }
        if (!hasPrompt)
        {
            int left = (frame.Width - Px(1920)) / 2;
            var hits = await Scan(new(left + Px(1100), Px(460), Px(205), Px(170))).ConfigureAwait(false);
            hasPrompt = hits.Any(hit => IsPrompt(hit.Text));
        }
        var rewards = await Scan(new(Px(48), Px(552), Px(265), Px(252))).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return Parse(hasPrompt, rewards);
    }
}
