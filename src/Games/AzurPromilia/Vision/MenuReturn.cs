using Apap.Core;

namespace Apap.Games.AzurPromilia.Vision;

/// <summary>Return from the system menu without navigating through unrelated menu entries.</summary>
internal sealed class MenuReturn
{
    internal enum Action { Continue, Escape, Wait, Review }
    private long _sentAt;
    private long _sentFrame;
    private long? _worldSince;
    private int _attempts;
    public bool Exhausted => _attempts >= 3;

    public void Reset()
    {
        _attempts = 0;
        _worldSince = null;
    }

    public Action Check(Scene scene, long now)
    {
        if (scene.Overlay != null || scene.InCombat || scene.Hits.ContainsKey("danger"))
        {
            _worldSince = null;
            return Action.Continue;
        }
        if (scene.Page == "ap.menu")
        {
            _worldSince = null;
            if (_attempts != 0 && now - _sentAt < 1650) return Action.Wait;
            if (_attempts != 0 && scene.FrameId == _sentFrame) return Action.Review;
            if (Exhausted) return Action.Review;
            _attempts++;
            _sentAt = now;
            _sentFrame = scene.FrameId;
            return Action.Escape;
        }
        if (_attempts == 0) return Action.Continue;
        if (scene.Page == "ap.world" && scene.MiniMap.HasValue)
        {
            // Do not open the map on a single frame of the closing animation.
            _worldSince ??= now;
            if (now - _worldSince < 110) return Action.Wait;
        }
        else if (scene.Page == "ap.unknown" && now - _sentAt < 3500)
        {
            _worldSince = null;
            return Action.Wait;
        }
        Reset();
        return Action.Continue;
    }
}
