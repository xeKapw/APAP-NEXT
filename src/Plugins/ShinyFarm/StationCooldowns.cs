using Apap.Core;
using Apap.Games.AzurPromilia;

namespace Apap.Plugins.ShinyFarm;

// Owned by one selection of lines, across its rounds and retries. The key is the authored
// centre, never the player's position or a vertex visited while searching a circuit.
public sealed class StationCooldowns(int intervalSec, KiboSite[] sites)
{
    private readonly WorldPoint[] _bosses = [.. sites.Select(s => new WorldPoint(s.X, s.Y))];
    public int IntervalSec { get; } = intervalSec;
    private readonly long _durationMs = (intervalSec > 0 ? intervalSec : 600) * 1000L;
    private readonly Dictionary<(string Map, int Layer, double X, double Y), (long Until, long Round)> _active = [];

    private static (string, int, double, double) Key(Route route, Waypoint p) =>
        (route.MapId, p.Layer, Math.Round(p.X, 1), Math.Round(p.Y, 1));

    internal bool Ordinary(Waypoint p) => p.Station is { Mode: not "boss" } area &&
        area.ResolveBoss(p.Position, _bosses) == null;

    // S never switches to camping on the basis of proximity alone.
    internal KiboSite? ShinyBoss(Waypoint p) =>
        p.Station is { Combat: "s", Mode: "boss" } area && area.ResolveBoss(p.Position, _bosses) is { } at
            ? sites[Array.IndexOf(_bosses, at)] : null;

    internal bool AtBoss(Waypoint p, KiboSite site, WorldPoint here) =>
        p.Station!.AtBoss(p.Position, here, new(site.X, site.Y), _bosses);

    // A slow patrol can outlast a short configured interval. Keep the first
    // observation in each window without extending it on every fight.
    public long FirstInWindow(long? first, long observed) =>
        first is long at && observed - at < _durationMs ? at : observed;

    public long Start(Route route, Waypoint point, long round, long observed, long now)
    {
        if (route.Purpose != RoutePurpose.Mixed || !Ordinary(point)) return 0;
        var key = Key(route, point);
        long until = observed + _durationMs;
        if (until <= now) return 0;
        if (_active.TryGetValue(key, out var prior) && prior.Until > observed)
        {
            _active[key] = (prior.Until, round);
            return 0;
        }
        _active[key] = (until, round);
        return until;
    }

    public bool HasReady(Route route, long now) => route.Points.Any(p => p.Station != null &&
        (_active.GetValueOrDefault(Key(route, p)).Until <= now || !Ordinary(p)));

    public long SkipMs(Route route, Waypoint point, long round, long now, bool hadReady)
    {
        if (route.Purpose != RoutePurpose.Mixed || point.Station == null ||
            !_active.TryGetValue(Key(route, point), out var entry) || entry.Until <= now || !Ordinary(point)) return 0;
        // A duplicate in this batch was already visited. If all sites were cooling
        // before this round, keep searching as in v92 instead of running empty loops.
        return hadReady || entry.Round == round ? entry.Until - now : 0;
    }
}
