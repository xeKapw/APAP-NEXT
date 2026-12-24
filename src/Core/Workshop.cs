using System.Text.Json;

namespace Apap.Core;

public sealed record CatalogItem(string Id, string Version, string Title, string Author, string Type, string Url,
    string Sha256, string Locale = "common", string MapId = "", string Description = "");
public sealed record PackVersion(string Id, string Version);
public sealed record Catalog(CatalogItem[] Packages, PackVersion[]? Blocked = null);
public sealed record InstalledPack(PackManifest Manifest, string Hash, string Source);
public sealed record PackageView(string Id, string Version, string Title, string Author, string Type,
    string Locale, string MapId, string Hash, string Source, string[] Installed, string Active,
    string[] Blocked, bool Available, string Description, string RemoteVersion, string RemoteHash, string RemoteType);

/// <summary>Immutable version directories, atomically switched pointers. User copies never live under this root.</summary>
public sealed class Workshop
{
    private sealed record Shelf(InstalledPack[] Versions, Dictionary<string, string> Active,
        Dictionary<string, string[]> History, PackVersion[] Blocked);

    private static readonly HttpClient Web = new(new HttpClientHandler { UseCookies = false })
        { Timeout = TimeSpan.FromMinutes(3) };
    private readonly string _root;
    private readonly string _game;
    private readonly Version _version;
    private readonly string _locale;
    private readonly string? _routeLocale;
    private readonly Action<PackManifest, string> _inspect;
    private readonly Action<PackManifest> _checkState;
    private readonly RecentLog _log;
    private Shelf _shelf;
    private CatalogItem[] _index = [];
    private string Pointers => Path.Combine(_root, "subscriptions.json");
    private string Cached => Path.Combine(_root, "catalog.json");

    public Workshop(string root, string game, Version version, string locale,
        Action<PackManifest, string> inspect, RecentLog log, Action<PackManifest> checkState, string? routeLocale = null)
    {
        _root = Directory.CreateDirectory(root).FullName;
        _game = game;
        _locale = locale;
        _routeLocale = routeLocale;
        _version = version;
        _log = log;
        _inspect = inspect;
        _checkState = checkState;
        _shelf = ReadCache(Pointers, new Shelf([], [], [], []), shelf =>
            shelf.Active != null && shelf.History != null && shelf.Blocked?.All(b => b != null) == true &&
            shelf.Versions?.All(v => v?.Manifest != null && PackFiles.ValidName(v.Manifest.Id) &&
                                     PackFiles.ValidName(v.Manifest.Version)) == true);
        _index = ReadCache(Cached, Array.Empty<CatalogItem>(), list => list.All(ValidItem));
        foreach (var (id, value) in _shelf.Active.ToArray())
        {
            try { _ = Verify(id, value); }
            catch (DataError error) when (error.Key == "pack.compatibility" || StateError(error))
            {
                _log.Add(error.Key, id);
                Unsubscribe(id);
            }
            catch (Exception error) when (error is DataError or IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
            {
                _log.Add("pack.disabled", id);
                Block([new(id, value)]);
            }
        }
    }

    private T ReadCache<T>(string path, T empty, Func<T, bool> valid) where T : class
    {
        if (!File.Exists(path)) return empty;
        try
        {
            var value = JsonFile.Read<T>(path);
            if (valid(value)) return value;
        }
        catch (Exception error) when (error is JsonException or DataError) { }
        _log.Add("pack.cacheInvalid", Path.GetFileName(path));
        File.Copy(path, path + "." + Guid.NewGuid().ToString("N") + ".bak");
        return empty;
    }

    private static bool ValidItem(CatalogItem item) => item != null && PackFiles.ValidName(item.Id) &&
        Version.TryParse(item.Version, out _) && !string.IsNullOrWhiteSpace(item.Title) &&
        !string.IsNullOrWhiteSpace(item.Author) && !string.IsNullOrWhiteSpace(item.Url) &&
        PackFiles.IsHash(item.Sha256) && PackFiles.Supports(item.Type);

    private void Store(Shelf updated)
    {
        JsonFile.Save(Pointers, updated);
        _shelf = updated;
    }

    private string DirectoryFor(string id, string version)
    {
        if (!PackFiles.ValidName(id) || !PackFiles.ValidName(version)) throw new DataError("pack.path");
        return Path.Combine(_root, id, version);
    }

    private InstalledPack Find(string id, string version) =>
        _shelf.Versions.FirstOrDefault(p => p.Manifest.Id == id && p.Manifest.Version == version)
        ?? throw new DataError("pack.missing");

    public IEnumerable<(InstalledPack Item, string Directory)> Active(string type)
    {
        var shelf = _shelf;
        foreach (var item in shelf.Versions)
        {
            var spec = item.Manifest;
            if (spec.Type == type && shelf.Active.GetValueOrDefault(spec.Id) == spec.Version)
                yield return (item, DirectoryFor(spec.Id, spec.Version));
        }
    }

    public object ActiveVersions() => _shelf.Active.Where(pair => pair.Value != "")
        .Select(pair => new { Id = pair.Key, Active = pair.Value }).ToArray();

    public string? ActiveVersion(string id) => _shelf.Active.GetValueOrDefault(id);

    public (string? Version, bool Update) InstallTarget(string id) =>
        (_index.FirstOrDefault(p => p.Id == id)?.Version, _shelf.Versions.Any(v => v.Manifest.Id == id));

    // Copied steps keep their original version after an update, rollback or unsubscribe.
    public PackManifest? PlaylistManifest(PackVersion source) => _shelf.Versions.FirstOrDefault(v => v.Manifest.Type == "playlist" &&
        v.Manifest.Id == source.Id && v.Manifest.Version == source.Version)?.Manifest;

    public PackageView[] Items()
    {
        var rows = new List<PackageView>();
        foreach (var id in _index.Select(p => p.Id).Concat(_shelf.Versions.Select(v => v.Manifest.Id)).Distinct())
        {
            var remote = _index.FirstOrDefault(p => p.Id == id);
            var versions = _shelf.Versions.Where(v => v.Manifest.Id == id).Reverse().ToArray();
            string active = _shelf.Active.GetValueOrDefault(id, "");
            var local = versions.FirstOrDefault(v => v.Manifest.Version == active) ?? versions.FirstOrDefault();
            var spec = local?.Manifest;
            var blocked = _shelf.Blocked.Where(b => b.Id == id).Select(b => b.Version).ToArray();
            var installed = versions.Select(v => v.Manifest.Version).ToArray();
            rows.Add(new(id, spec?.Version ?? remote!.Version, spec?.Title ?? remote!.Title,
                spec?.Author ?? remote!.Author, spec?.Type ?? remote!.Type, spec?.Locale ?? remote?.Locale ?? "common",
                spec?.MapId ?? remote?.MapId ?? "", local?.Hash ?? remote!.Sha256, local?.Source ?? "catalog",
                installed, active, blocked,
                remote != null && !blocked.Contains(remote.Version) && !installed.Contains(remote.Version) &&
                    (spec == null || spec.Type == remote.Type),
                spec?.Description ?? remote?.Description ?? "", remote?.Version ?? "", remote?.Sha256 ?? "",
                remote?.Type ?? ""));
        }
        return [.. rows];
    }

    private void Block(IEnumerable<PackVersion> entries)
    {
        var blocked = _shelf.Blocked.Union(entries).ToArray();
        var selected = new Dictionary<string, string>(_shelf.Active);
        foreach (var item in blocked)
            if (selected.GetValueOrDefault(item.Id) == item.Version) selected.Remove(item.Id);
        Store(_shelf with { Active = selected, Blocked = blocked });
    }

    private static Uri Https(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.UserInfo.Length != 0) throw new DataError("pack.url");
        return uri;
    }

    private static async Task Download(Uri uri, Stream destination, int limit, CancellationToken cancel)
    {
        using var response = await Web.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancel);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > limit) throw new DataError("pack.size");
        await using var src = await response.Content.ReadAsStreamAsync(cancel);
        var buffer = new byte[81920];
        int n;
        while ((n = await src.ReadAsync(buffer, cancel)) > 0)
        {
            if (destination.Position + n > limit) throw new DataError("pack.size");
            await destination.WriteAsync(buffer.AsMemory(0, n), cancel);
        }
    }

    public async Task RefreshAsync(string url, CancellationToken cancel)
    {
        var baseUrl = Https(url);
        using var memory = new MemoryStream();
        await Download(baseUrl, memory, 4 * 1024 * 1024, cancel);
        var catalog = JsonSerializer.Deserialize<Catalog>(memory.ToArray(), JsonFile.Options);
        if (catalog?.Packages == null) throw new DataError("pack.index");
        var rows = new List<CatalogItem>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in catalog.Packages)
        {
            if (!ValidItem(p) || !names.Add(p.Id) ||
                !Uri.TryCreate(baseUrl, p.Url, out var resolved)) throw new DataError("pack.index");
            rows.Add(p with { Url = Https(resolved.AbsoluteUri).AbsoluteUri });
        }
        if (catalog.Blocked is { Length: > 0 } removed)
        {
            if (removed.Any(p => p == null || !PackFiles.ValidName(p.Id) || !Version.TryParse(p.Version, out _)))
                throw new DataError("pack.index");
            Block(removed);
        }
        JsonFile.Save(Cached, rows);
        _index = [.. rows];
    }

    public async Task SubscribeAsync(string id, CancellationToken cancel)
    {
        var item = _index.FirstOrDefault(p => p.Id == id) ?? throw new DataError("pack.missing");
        if (_shelf.Blocked.Contains(new(id, item.Version))) throw new DataError("pack.disabled");
        var tmp = Path.Combine(_root, ".download-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await Download(Https(item.Url), stream, 192 * 1024 * 1024, cancel);
            if (!PackFiles.Digest(tmp).Equals(item.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new DataError("pack.digest");
            Import(tmp, item);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    public void Import(string source, CatalogItem? remote = null, Action<PackVersion>? identified = null)
    {
        var (spec, hash) = PackFiles.Install(source, _root, _game, _version, _locale, (pack, path) =>
        {
            identified?.Invoke(new(pack.Id, pack.Version));
            if (_shelf.Blocked.Contains(new(pack.Id, pack.Version))) throw new DataError("pack.disabled");
            if (remote != null && (pack.Id != remote.Id || pack.Version != remote.Version || pack.Type != remote.Type))
                throw new DataError("pack.manifest");
            if (_shelf.Versions.Any(p => p.Manifest.Id.Equals(pack.Id, StringComparison.OrdinalIgnoreCase) &&
                    (p.Manifest.Id != pack.Id || p.Manifest.Type != pack.Type)))
                throw new DataError("pack.versionConflict");
            _inspect(pack, path);
            CheckState(pack);
        }, _routeLocale);
        var next = _shelf.Versions;
        if (!next.Any(x => x.Manifest.Id == spec.Id && x.Manifest.Version == spec.Version))
            next = [.. next, new(spec, hash, remote == null ? "local" : "catalog")];
        Select(_shelf with { Versions = next }, spec.Id, spec.Version);
    }

    private static bool StateError(DataError error) => error.Key is "pack.stateIncompatible" or "pack.stateDeclaration" or "pack.stateUnreadable";

    private void CheckState(PackManifest spec)
    {
        try { _checkState(spec); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or
            DataError { Key: "pack.path" or "storage.access" })
        {
            throw new DataError("pack.stateUnreadable", e);
        }
    }

    private InstalledPack Verify(string id, string version, bool forExport = false)
    {
        var existing = Find(id, version);
        if (_shelf.Blocked.Contains(new(id, version))) throw new DataError("pack.disabled");
        var path = DirectoryFor(id, version);
        var spec = PackFiles.Check(path, _game, _version, _locale, _routeLocale);
        if (spec.Id != id || spec.Version != version || PackFiles.Digest(Path.Combine(path, "manifest.json")) != existing.Hash)
            throw new DataError("pack.digest");
        _inspect(spec, path);
        if (!forExport) CheckState(spec);
        return existing;
    }

    private void Select(Shelf shelf, string id, string version)
    {
        var active = new Dictionary<string, string>(shelf.Active);
        var history = new Dictionary<string, string[]>(shelf.History);
        var previous = active.GetValueOrDefault(id);
        if (!string.IsNullOrEmpty(previous) && previous != version)
            history[id] = [previous, .. history.GetValueOrDefault(id, []).Where(v => v != previous && v != version)];
        if (version.Length == 0) active.Remove(id);
        else
        {
            string type = shelf.Versions.First(p => p.Manifest.Id == id && p.Manifest.Version == version).Manifest.Type;
            if (type is "map" or "visual")
                foreach (var other in shelf.Versions.Where(p => p.Manifest.Type == type)) active.Remove(other.Manifest.Id);
            active[id] = version;
        }
        Store(shelf with { Active = active, History = history });
    }

    public void Activate(string id, string version)
    {
        _ = Verify(id, version);
        Select(_shelf, id, version);
    }

    public void Unsubscribe(string id)
    {
        if (!_shelf.Active.ContainsKey(id)) throw new DataError("pack.missing");
        Select(_shelf, id, "");
    }

    public void Rollback(string id)
    {
        var candidates = _shelf.History.GetValueOrDefault(id, []);
        foreach (var version in candidates)
        {
            if (_shelf.Active.GetValueOrDefault(id) == version || _shelf.Blocked.Contains(new(id, version))) continue;
            try
            {
                Activate(id, version);
                return;
            }
            catch (DataError error) when (error.Key == "pack.compatibility")
            {
                _log.Add(error.Key, id + " " + version);
            }
            // A state mismatch is local to the profiles, not a broken release. Report it without switching further.
            catch (Exception ex) when (ex is DataError error ? !StateError(error) : ex is IOException or JsonException or InvalidDataException)
            {
                _log.Add("pack.disabled", id + " " + version);
                Block([new(id, version)]);
            }
        }
        throw new DataError("pack.noRollback");
    }

    public void Export(string id, string version, string destination)
    {
        var pack = Verify(id, version, forExport: true);
        var source = DirectoryFor(id, version);
        PackFiles.Archive(destination, pack.Manifest, name => File.OpenRead(Path.Combine(source, name)));
    }
}
