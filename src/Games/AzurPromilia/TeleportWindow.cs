namespace Apap.Games.AzurPromilia;

// Loading has no deadline. Only an unrecognized transition and the subsequent fix are bounded.
internal sealed class TeleportWindow(long clickedAt)
{
    public long ClickedAt { get; } = clickedAt;
    private long? _unknownSince;
    private long? _worldAt;
    public long? NextCrestAt { get; private set; }

    public void ObserveCrest(long now, bool visible)
    {
        NextCrestAt = visible ? now + 1000 : null;
        if (visible) _unknownSince = null;
    }

    public bool Locating => _worldAt.HasValue;
    public bool Expired(long now) => now - _worldAt >= 60000;

    public void World(long now) => _worldAt ??= now;

    public bool WaitForLoading(long now, bool recognized)
    {
        if (recognized) _unknownSince = null;
        else _unknownSince ??= now;
        return _unknownSince == null || Geometry.AwaitTeleport(_unknownSince.Value, now);
    }
}
