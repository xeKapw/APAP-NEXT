using Apap.Games.AzurPromilia;

namespace Apap.Desktop;

internal sealed partial class Workbench
{
    private sealed record WikiRestorePlan(string Token, string MapId, HashSet<string> Active, string[] Ids, string[]? Custom);
    private WikiRestorePlan? _wikiPlan;
    private Dictionary<string, long> _wikiMarks = [];
    private string? _wikiOriginal;
    private string? _wikiPath;
    private volatile HashSet<string> _wikiActive = [];
    private long _wikiNext = long.MaxValue;
    private string ProgressFile => ProfileFile(_root, IsJapanese, "wiki-progress.json");

    // Keep the same set instance between deadlines so the overlay can reuse its pin cache.
    private HashSet<string> Collected
    {
        get
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (now >= Volatile.Read(ref _wikiNext))
                lock (_control)
                    if (now >= _wikiNext) RefreshWikiMarks(now);
            return _wikiActive;
        }
    }

    private void RefreshWikiMarks(long now)
    {
        var (active, next) = _wiki?.ActiveMarks(_wikiMarks, now) ?? (new HashSet<string>(_wikiMarks.Keys), long.MaxValue);
        _wikiActive = active;
        Volatile.Write(ref _wikiNext, next);
        _wikiPlan = null;
    }

    private void LoadWikiMarks()
    {
        _customUndo = null;
        _wikiPath = null;
        _wikiMarks = [];
        _wikiOriginal = null;
        string path = ProgressFile;
        try
        {
            if (File.Exists(path))
            {
                string json = File.ReadAllText(path);
                // Legacy arrays have one reliable time only: the last write to the file.
                if (json.TrimStart().StartsWith('['))
                {
                    var modified = new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeMilliseconds();
                    var ids = JsonSerializer.Deserialize<HashSet<string>>(json, JsonFile.Options);
                    if (ids == null || ids.Any(string.IsNullOrEmpty)) throw new DataError("error.json");
                    _wikiMarks = ids.ToDictionary(id => id, _ => modified);
                }
                else
                {
                    var marks = JsonSerializer.Deserialize<Dictionary<string, long>>(json, JsonFile.Options);
                    if (marks == null || marks.Any(m => m.Key.Length == 0 || m.Value is < 0 or > 253402300799999))
                        throw new DataError("error.json");
                    _wikiMarks = marks;
                }
                _wikiOriginal = json;
            }
            _wikiPath = path;
        }
        catch (Exception e) when (e is IOException or DataError or JsonException or UnauthorizedAccessException) { NoteFault(e); }
        RefreshWikiMarks(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    private void SaveWikiMarks(HashSet<string> active, IEnumerable<string> remove, string? add = null)
    {
        if (_child || _wikiPath != ProgressFile) throw new DataError("storage.changed");
        var next = active.ToDictionary(id => id, id => _wikiMarks[id]);
        foreach (var id in remove) next.Remove(id);
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (add != null) next[add] = now;
        string json = JsonSerializer.Serialize(next, JsonFile.Options);
        JsonFile.SaveSerialized(_wikiPath, json, _wikiOriginal);
        _wikiOriginal = json;
        _wikiMarks = next;
        RefreshWikiMarks(now);
    }

    private object PreviewWikiRestore(bool current, string mode, string[] layers)
    {
        lock (_control)
        {
            if (_child) throw new DataError("session.guard.overlay");
            var wiki = _wiki ?? throw new DataError("hud.restoreChanged");
            string mapId = current ? _library.Atlas.Id : "";
            if (current && mapId.Length == 0) throw new DataError("hud.noCurrentMap");
            var active = Collected;
            string[]? targets = mode switch
            {
                "all" => null,
                "layers" => layers,
                "custom" => _overlayOptions.CustomTargets ?? [],
                _ => throw new DataError("hud.restoreChanged")
            };
            var scope = wiki.Marked(active, mapId, null);
            var counts = scope.GroupBy(p => p.Layer).ToDictionary(g => g.Key, g => g.Count());
            var selected = targets == null ? scope : wiki.Marked(active, mapId, targets);
            var ids = selected.Select(p => p.Id).Distinct().ToArray();
            string token = Guid.NewGuid().ToString("N");
            _wikiPlan = new(token, mapId, active, ids, mode == "custom" ? targets : null);
            return new { token, mapId, count = ids.Length, counts };
        }
    }

    private int RestoreWiki(string token)
    {
        lock (_control)
        {
            var plan = _wikiPlan;
            if (plan == null || plan.Token != token) throw new DataError("hud.restoreChanged");
            _wikiPlan = null;
            if (plan.Active != Collected || plan.MapId != "" && plan.MapId != _library.Atlas.Id ||
                plan.Custom != null && !plan.Custom.SequenceEqual(_overlayOptions.CustomTargets ?? []))
                throw new DataError("hud.restoreChanged");
            if (plan.Ids.Length > 0) SaveWikiMarks(plan.Active, plan.Ids);
            if (_customUndo?.Pin.Wiki is { } point && plan.Ids.Contains(point.Id)) _customUndo = null;
            return plan.Ids.Length;
        }
    }
}
