using Apap.Core;
using System.Globalization;

namespace Apap.Games.AzurPromilia;

public sealed record DiscoverySnapshot(IReadOnlyList<Discovery> Rows,
    IReadOnlyDictionary<long, DiscoveryMeasurement> Measurements)
{
    // Journal timestamps are local. The game day changes at 04:00, not midnight.
    public static DateTime ScanDay(DateTimeOffset local) => local.DateTime.AddHours(-4).Date;

    public Discovery[] OverlayPins(AtlasInfo atlas, bool eggs, bool special, DateTime scanDay) => Rows.Where(d =>
        d.MapId == atlas.Id && string.IsNullOrEmpty(d.Review) && atlas.Contains(d.Position) &&
        (d.Source == "manual" || ScanDay(d.Time) == scanDay) &&
        (eggs && d.Kind == "discovery.egg" || special && d.Kind == "discovery.special") &&
        !d.Detail.EndsWith("|unknown", StringComparison.Ordinal)).ToArray();

    internal HashSet<long> FirstSightings { get; init; } = [];
    public bool IsFirstSighting(long id) => FirstSightings.Contains(id);
}

public sealed partial class KiboResources
{
    private readonly Lock _gate = new();
    private long _revision = -1;
    private DiscoverySnapshot? _snapshot;
    private RunJournal? _source;

    public DiscoverySnapshot Snapshot(RunJournal journal, Func<string, KiboMap>? catalog = null)
    {
        lock (_gate)
        {
            long revision = journal.DiscoveryRevision;
            if (_snapshot != null && journal == _source && _revision == revision) return _snapshot;
            var indexes = new Dictionary<string, HabitatIndex>();
            string? Site(DiscoveryMeasurement obs)
            {
                string map = obs.Item.MapId;
                if (catalog == null) return null;
                if (!indexes.TryGetValue(map, out var index))
                    indexes[map] = index = _indexes.GetValue(catalog(map), static m => new HabitatIndex(m));
                return index.Match(obs).Habitat?.Id;
            }
            _snapshot = Group(journal.ReadDiscoveries().ToArray(), Site);
            _source = journal;
            _revision = revision;
            return _snapshot;
        }
    }

    internal static bool FarmSource(Discovery item) => item.Plugin == "farm" && RunId(item).HasValue;
    internal static bool Encounter(Discovery item) => FarmSource(item) && item.Detail.StartsWith("encounter|", StringComparison.Ordinal);
    internal const string ScanPrefix = "explore:";
    public static string Origin(long run, bool exploring = false) =>
        (exploring ? ScanPrefix : "patrol:") + run.ToString(CultureInfo.InvariantCulture);

    internal static long? RunId(Discovery d)
    {
        int prefix = d.Source.StartsWith(ScanPrefix, StringComparison.Ordinal) ? ScanPrefix.Length :
            d.Source.StartsWith("patrol:", StringComparison.Ordinal) ? "patrol:".Length : 0;
        return prefix > 0 && long.TryParse(d.Source.AsSpan(prefix), NumberStyles.None, CultureInfo.InvariantCulture, out long run) && run > 0
            ? run : null;
    }

    public static DiscoveryContext? Lookup(RunJournal journal, DiscoverySnapshot snapshot, long id, string mapId)
    {
        var item = snapshot.Rows.FirstOrDefault(d => d.Id == id && d.MapId == mapId);
        if (item == null) return null;
        return RunId(item) is { } run ? journal.LookupDiscovery(item, run) : new(item, null, "", null);
    }

    // Attach candidates to the strongest location, never to the last attached point. In
    // particular A--B--C cannot make A and C identical by transitive radius expansion.
    private static bool Compatible(DiscoveryMeasurement item, List<DiscoveryMeasurement> group,
        Func<DiscoveryMeasurement, string?>? site)
    {
        var anchor = group[0];
        double meters = item.Item.Position.DistanceTo(anchor.Item.Position);
        if (meters > 8) return false;
        foreach (var prior in group)
        {
            if (item.Proof is not { } a || prior.Proof is not { } b) continue;
            if (a.Peers?.Contains(b.Track) == true || b.Peers?.Contains(a.Track) == true) return false;
        }
        if (meters <= 4) return true;
        if (item.Item.Kind != "discovery.special" || item.Quality < 201 || anchor.Quality < 201) return false;
        // A better fix from another lap may replace the anchor. Keep the original lap's
        // handoff evidence, but never grow the eight-metre radius around the best fix.
        if (group.Any(prior => prior.Item.Position.DistanceTo(anchor.Item.Position) <= 4 && Handoff(item, prior))) return true;
        return meters <= 6 && item.Item.Source != anchor.Item.Source &&
            item.Proof != null && anchor.Proof != null &&
            site?.Invoke(item) is { } id && site(anchor) == id;
    }

    private static bool Handoff(DiscoveryMeasurement item, DiscoveryMeasurement anchor)
    {
        double meters = item.Item.Position.DistanceTo(anchor.Item.Position);
        // A moving special can drift beyond the ordinary radius. Require a continuous
        // handoff between two independent near-field observations in the same run.
        if (meters > 8 || item.Item.Source != anchor.Item.Source ||
            item.Quality < 200 || anchor.Quality < 200 ||
            item.Proof is not { } one || anchor.Proof is not { } two) return false;
        var (before, after) = one.FirstMs < two.FirstMs ? (one, two) : (two, one);
        if (after.FirstMs - before.LastMs is not (>= 0 and <= 3500) ||
            before.LastPoint is not { } p || after.FirstPoint is not { } q) return false;
        // Nearby tracks can move several metres while the player brakes for a second look.
        // Keep the stricter continuity requirement for more distant centres.
        return p.DistanceTo(q) <= (meters <= 6 ? 6 : 2.5);
    }

    // Input is ordered by measurement quality descending, then by stable record id.
    internal static DiscoverySnapshot Group(IEnumerable<DiscoveryMeasurement> ranked,
        Func<DiscoveryMeasurement, string?>? site = null)
    {
        var days = new Dictionary<(DateTime, string, string, bool), List<List<DiscoveryMeasurement>>>();
        var visible = new List<Discovery>();
        var first = new HashSet<long>();
        var locations = new Dictionary<long, DiscoveryMeasurement>();
        var views = new Dictionary<(DateTime, string, string, bool), WorldPoint>();
        foreach (var obs in ranked)
        {
            var d = obs.Item;
            if (Encounter(d) || RunId(d) == null ||
                d.Kind is not ("discovery.egg" or "discovery.special"))
            {
                visible.Add(d);
                first.Add(d.Id);
                continue;
            }
            var day = DiscoverySnapshot.ScanDay(d.Time);
            if (obs.Proof is { Image: { Length: > 0 } image, Origin: { } origin })
            {
                var view = (day, d.MapId, image, FarmSource(d));
                if (views.TryGetValue(view, out var actual) && actual.DistanceTo(origin) > 4) continue;
                views.TryAdd(view, origin);
            }
            var key = (day, d.MapId, d.Kind, FarmSource(d));
            if (!days.TryGetValue(key, out var groups)) days[key] = groups = [];
            var options = groups.Where(g => Compatible(obs, g, site)).Take(2).ToArray();
            // A clipped bearing compatible with two measured sites cannot identify either.
            // Retain the raw row without adding a third marker between the sites.
            if (options.Length > 1 && obs.Quality < 200 && options.All(g => g[0].Quality >= 200)) continue;
            if (options.Length == 1) options[0].Add(obs);
            else groups.Add([obs]);
        }
        foreach (var group in days.Values.SelectMany(groups => groups))
        {
            first.Add(group.Min(m => m.Item.Id));
            // Preserve the review target (including an explicit undo) when a better fix arrives.
            var chosen = group.FirstOrDefault(m => m.Item.Review != null) ?? group[0];
            visible.Add(chosen.Item);
            if (chosen.Item.Kind == "discovery.special") locations[chosen.Item.Id] = chosen;
        }
        var rows = visible.OrderByDescending(x => x.Time).ThenByDescending(x => x.Id).ToArray();
        return new(Array.AsReadOnly(rows), locations.AsReadOnly()) { FirstSightings = first };
    }
}
