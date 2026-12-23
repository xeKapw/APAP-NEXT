using Apap.Core;

namespace Apap.Games.AzurPromilia.Vision;

/// <summary>Observe subscription delivery and the non-interactive receipt independently.
/// The countdown awards automatically. A late observer may only see the receipt.</summary>
internal sealed class DeliveryPopup
{
    public enum Decision { Other, Wait, Close, Review }

    private long _until;
    private long _seenAt;
    private long? _clickedAt;
    private Pixel? _hint;
    private int _monthlyClicks;
    private long? _missingSince;

    public void Clicked(long now, bool monthly)
    {
        _clickedAt = now;
        if (monthly) _monthlyClicks++;
    }

    public void Reset()
    {
        _until = 0;
        _hint = null;
        _clickedAt = null;
        _monthlyClicks = 0;
        _missingSince = null;
    }

    public Decision Observe(Scene scene, PixelRect content, long now, out Pixel target)
    {
        target = default;
        if (scene.InCombat || scene.Overlay is "ap.cost" or "ap.reconnect" ||
            scene.Hits.ContainsKey("danger") || scene.Hits.ContainsKey("purchaseOffer"))
        {
            Reset();
            return scene.Overlay is "ap.subscription" or "ap.receipt" or "ap.monthlyReceipt" ? Decision.Review : Decision.Other;
        }
        if (scene.Overlay == "ap.subscription")
        {
            _hint = null;
            if (_until == 0) _until = now + 10000;
            if (now >= _until) return Decision.Review;
            return Decision.Wait;
        }
        if (scene.Overlay == "ap.monthlyReceipt")
        {
            _missingSince = null;
            if (!scene.Hits.TryGetValue("monthlyReward", out var drop) || _monthlyClicks >= 3)
                return Decision.Review;
            if (_clickedAt is { } lastClick && now - lastClick < 950) return Decision.Wait;
            target = new(drop.Center.X, drop.Center.Y + (int)Math.Round(60 * content.Height / 1080.0));
            return Decision.Close;
        }
        if (_monthlyClicks > 0)
        {
            // A fading receipt must not fall through to a second, generic OCR click.
            _missingSince ??= now;
            if (now - _missingSince < 250) return Decision.Wait;
            if (scene.Overlay == "ap.receipt") return Decision.Review;
            Reset();
            return Decision.Other;
        }
        if (scene.Overlay != "ap.receipt")
        {
            _hint = null;
            // The world can briefly show between the countdown and the receipt.
            if (_clickedAt == null && (scene.Page is "ap.unknown" or "ap.world") &&
                (scene.Overlay is null or "ap.unknown") && now < _until)
                return Decision.Wait;
            Reset();
            return Decision.Other;
        }

        _until = now + 5000;
        if (_clickedAt is { } clicked) return now - clicked > 3500 ? Decision.Review : Decision.Wait;
        if (scene.Page != "ap.unknown" || scene.MiniMap != null || content.Width < 2 || content.Height < 2 ||
            !scene.Hits.TryGetValue("receiptTitle", out var title) ||
            !scene.Hits.TryGetValue("receiptBlank", out var hint) ||
            Math.Abs(title.Center.X - content.Center.X) > content.Width * .10 ||
            Math.Abs(hint.Center.X - content.Center.X) > content.Width * .08 ||
            Math.Abs(title.Center.Y - content.Y - content.Height * .325) > content.Height * .05 ||
            Math.Abs(hint.Center.Y - content.Y - content.Height * .75) > content.Height * .04)
        {
            _hint = null;
            return Decision.Review;
        }
        if (_hint is not { } last ||
            Math.Abs(last.X - hint.Center.X) > content.Width * .02 ||
            Math.Abs(last.Y - hint.Center.Y) > content.Height * .02)
        {
            _seenAt = now;
            _hint = hint.Center;
            return Decision.Wait;
        }
        // The full receipt geometry was rechecked above. WGC need not present a new static image.
        if (now - _seenAt < 230) return Decision.Wait;
        // Click below the instruction, never on the row of items.
        target = new(content.Center.X, content.Y + (int)(content.Height * .83));
        return Decision.Close;
    }
}
