using Apap.Games.AzurPromilia;

namespace Apap.Plugins.Home;

// Created for a single execution. Positions are scroll counts from the top, never absolute screen clicks.
public sealed partial class HomeBuildings
{
    private readonly Dictionary<(string Kind, int Number), int> _positions = [];
    private int _scrolls, _stationary;
    private string? _lastRows;
    public bool Complete { get; private set; }
    public void Restore(HomeIndex index, DateTimeOffset now)
    {
        Clear();
        if (index.SmeltCandidates != null && (now < index.SmeltVerified || now - index.SmeltVerified >= TimeSpan.FromHours(6))) return;
        if (index.Buildings is not { Length: <= 1600 } saved || now < index.BuildingsChecked ||
            now - index.BuildingsChecked >= TimeSpan.FromHours(6) || saved.Any(b => b == null ||
                b.Kind is not ("mill" or "hatch" or "furnace" or "foundry") || b.Number is < 1 or > 400 || b.Scroll is < 0 or > 36)) return;
        foreach (var b in saved) _positions.TryAdd((b.Kind, b.Number), b.Scroll);
        Complete = true;
    }

    private string Signature => string.Join(",", Smelters.OrderBy(u => u.Number).ThenBy(u => u.Kind, StringComparer.Ordinal)
        .Select(u => $"{u.Kind}.{u.Number}"));

    private void ReplaceSmelters((string Kind, int Number)[] verified)
    {
        var offsets = Smelters.GroupBy(u => u.Number).ToDictionary(g => g.Key, g => g.Min(u => _positions[u]));
        foreach (var key in Smelters.ToArray()) _positions.Remove(key);
        foreach (var key in verified) _positions[key] = offsets[key.Number];
    }

    public HomeIndex Save(HomeIndex previous, DateTimeOffset now)
    {
        if (!Complete) return previous;
        if (previous.SmeltCandidates == Signature && now >= previous.SmeltVerified &&
            now - previous.SmeltVerified < TimeSpan.FromHours(6))
        {
            var cached = new HomeBuildings();
            cached.Restore(previous, now);
            var verified = cached.Smelters.ToArray();
            if (verified.Length > 0 && SmeltPlan.Conflicts(verified).Length == 0 &&
                verified.All(v => Smelters.Any(u => u.Number == v.Number)))
            {
                ReplaceSmelters(verified);
                return Snapshot(previous, now);
            }
        }
        return Snapshot(previous with { SmeltCandidates = null, SmeltVerified = default }, now);
    }

    public HomeIndex ConfirmSmelters(HomeIndex previous, (string Kind, int Number)[] verified, DateTimeOffset now)
    {
        if (!Complete || verified.Length == 0 || SmeltPlan.Conflicts(verified).Length != 0 ||
            verified.Any(v => !Smelters.Any(u => u.Number == v.Number))) return previous;
        string candidates = Signature;
        ReplaceSmelters(verified);
        return Snapshot(previous with { SmeltCandidates = candidates, SmeltVerified = now }, previous.BuildingsChecked);
    }

    private HomeIndex Snapshot(HomeIndex previous, DateTimeOffset now) => previous with
    {
        BuildingsChecked = now,
        Buildings = _positions.Select(p => new BuildingPosition(p.Key.Kind, p.Key.Number, p.Value)).ToArray()
    };

    public void Clear()
    {
        Complete = false;
        _scrolls = _stationary = 0;
        _lastRows = null;
        _positions.Clear();
    }

    public int[] Numbers(string kind) => _positions.Keys.Where(k => k.Kind == kind).Select(k => k.Number).Order().ToArray();
    public int Scroll(string kind, int number) => _positions.GetValueOrDefault((kind, number));
    public IEnumerable<(string Kind, int Number)> Smelters => _positions.Keys.Where(k => k.Kind is "furnace" or "foundry");

    public void Add(string key, int scroll)
    {
        int dot = key.IndexOf('.');
        if (dot > 0 && key[..dot] is "furnace" or "foundry" or "hatch" or "mill" &&
            int.TryParse(key[(dot + 1)..], out int id) && id > 0) _positions.TryAdd((key[..dot], id), scroll);
    }

    public bool ObserveRows(string rows)
    {
        _stationary = rows.Length > 0 && rows == _lastRows ? _stationary + 1 : 0;
        _lastRows = rows;
        Complete = _stationary >= 2;
        return Complete || _scrolls >= 36;
    }
}
