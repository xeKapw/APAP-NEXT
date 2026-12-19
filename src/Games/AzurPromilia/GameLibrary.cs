using System.Security.Cryptography;
using System.Text.Json;
using Apap.Core;
using Apap.Games.AzurPromilia.Vision;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia;

public sealed class GameLibrary
{
    public const string GameId = "azur-promilia";
    public static bool Supported(string? id) => id is "sprout-valley" or "felis";
    private string _localMap = "sprout-valley";
    private string SelectedFile => Path.Combine(_home, "maps", "selected.json");
    private string _atlasDirectory => Path.Combine(_home, "maps", _localMap);
    public string? PreferredRoute { get; private set; }
    private readonly string _home;
    private readonly string _content;
    private readonly string _routes;
    private readonly RecentLog _log;
    private readonly Action<Job> _validateJob;
    private readonly PageGraph _graph;
    private readonly string _locale;
    private readonly Version _version;
    private readonly Dictionary<string, (Route Route, RouteSource Source, string Path, string Hash)> _library = [];
    private readonly Dictionary<string, NavMeshPack?> _navMeshes = [];
    private string AtlasConfig => Path.Combine(_atlasDirectory, "active.json");
    private sealed record LocalAtlas(AtlasInfo Data, string Image, string? PreferredRoute = null);

    public Workshop Workshop { get; }
    public AtlasInfo Atlas { get; private set; } = new();
    public string? MapPath { get; private set; }
    public string? ModelsPath => Path.Combine(_home, "models");
    public string VisualRoot { get; private set; } = "";

    public GameLibrary(string home, string contentRoot, Version version, string locale, RecentLog log,
        Action<Job> validateJob)
    {
        _home = home;
        _locale = locale;
        _version = version;
        _content = Path.Combine(contentRoot, "games", GameId);
        _log = log;
        _validateJob = validateJob;
        _routes = Directory.CreateDirectory(Path.Combine(home, "routes")).FullName;
        if (File.Exists(SelectedFile))
        {
            try
            {
                var id = JsonFile.Read<string>(SelectedFile);
                if (Supported(id)) _localMap = id;
                else _log.Add("atlas.invalid");
            }
            catch (Exception e) when (e is JsonException or DataError or IOException) { _log.Add("atlas.invalid"); }
        }
        Directory.CreateDirectory(_atlasDirectory);
        _graph = new PageGraph(JsonFile.Read<PageSet>(Path.Combine(_content, "navigation.json")));
        foreach (var id in _graph.Rejected) _log.Add("nav.invalidEdge", id);
        Workshop = new Workshop(Path.Combine(home, "workshop"), GameId, version, locale, (pack, path) =>
        {
            try { Inspect(pack, path); }
            catch (OpenCVException e) { throw new DataError("pack.manifest", e); }
        }, log);
        Reload();
    }

    private readonly Dictionary<string, KiboSite[]> _teleports = [];

    public GameAssets Assets() => Assets(Atlas, MapPath);

    private GameAssets Assets(AtlasInfo atlas, string? image)
    {
        if (!_teleports.TryGetValue(atlas.Id, out var nodes))
        {
            string path = Path.Combine(_content, "kibo", "v1", $"relief-{atlas.Id}.json");
            nodes = [];
            try
            {
                if (File.Exists(path))
                    nodes = (JsonFile.Read<ReliefNodes>(path).Teleports ?? []).Where(n => n is { Teleportable: true, Label.Length: > 0 }).ToArray();
            }
            catch (Exception e) when (e is DataError or JsonException or IOException or UnauthorizedAccessException)
            {
                _log.Add("atlas.invalid", Path.GetFileName(path));
            }
            _teleports[atlas.Id] = nodes;
        }
        return new(VisualRoot, ModelsPath, _graph, atlas, image, NavMeshFor(atlas.Id))
        {
            Teleports = nodes, TerrainCache = Path.Combine(_home, "cache", "localization")
        };
    }

    // Read-only lookup for queued jobs. Switching the editor never changes a running job's imagery.
    public GameAssets AssetsFor(string id)
    {
        if (!Supported(id)) throw new DataError("atlas.invalid");
        if (id == Atlas.Id) return Assets();
        var dir = Path.Combine(_home, "maps", id);
        var path = Path.Combine(dir, "active.json");
        if (!File.Exists(path)) return Assets(new(Id:id), null);
        var local = JsonFile.Read<LocalAtlas>(path);
        if (local.Data?.Id != id) throw new DataError("atlas.invalid");
        var image = PackFiles.ValidName(local.Image) ? Path.Combine(dir, local.Image) : null;
        if (!File.Exists(image)) image = null;
        return Assets(ValidateAtlas(local.Data) with { HasImage = image != null }, image);
    }

    public NavMeshPack? NavMeshFor(string id)
    {
        if (!Supported(id)) return null;
        if (_navMeshes.TryGetValue(id, out var cached)) return cached;
        NavMeshPack? loaded = null;
        try { loaded = NavMeshPack.TryLoadForMap(_home, id); }
        catch (Exception e) when (e is DataError or IOException or UnauthorizedAccessException)
        {
            _log.Add("nav.meshInvalid", id);
        }
        _navMeshes[id] = loaded;
        return loaded;
    }

    public AtlasInfo[] Atlases() => new[] { "sprout-valley", "felis" }.Select(id =>
    {
        try { return AssetsFor(id).Atlas; }
        catch (Exception e) when (e is JsonException or DataError or IOException)
        {
            _log.Add("atlas.invalid", id);
            return new AtlasInfo(Id: id);
        }
    }).ToArray();

    private static AtlasInfo ReadAtlas(string directory, string hash)
    {
        var data = JsonFile.Read<AtlasInfo>(Path.Combine(directory, "atlas.json"));
        return ValidateAtlas(data) with { Revision = hash, HasImage = true };
    }

    private static AtlasInfo ValidateAtlas(AtlasInfo data)
    {
        if (data == null || !Supported(data.Id) || data.Width is <= 0 or > 32768 || data.Height is <= 0 or > 32768
            || data.MetersPerPixel <= 0 || string.IsNullOrWhiteSpace(data.Version)) throw new DataError("atlas.invalid");
        return data;
    }

    private void Inspect(PackManifest manifest, string directory)
    {
        if (!string.IsNullOrWhiteSpace(manifest.MapId) && !Supported(manifest.MapId)) throw new DataError("route.version");
        switch (manifest.Type)
        {
            case "route":
                foreach (string name in manifest.Files.Keys)
                {
                    _ = CheckStored(JsonFile.Read<Route>(Path.Combine(directory, name)));
                }
                break;
            case "map":
                var data = ReadAtlas(directory, "");
                if (!string.IsNullOrEmpty(manifest.MapId) && manifest.MapId != data.Id)
                    throw new DataError("route.version");
                using (var image = Cv2.ImDecode(File.ReadAllBytes(Path.Combine(directory, "atlas.png")), ImreadModes.Color))
                {
                    if (image.Width != data.Width || image.Height != data.Height) throw new DataError("atlas.invalid");
                }
                break;
            case "visual":
                using (var rules = ScreenRules.Load(Path.Combine(directory, "visual"), _locale))
                    if (rules.Pages.Length == 0) throw new DataError("pack.manifest");
                break;
            case "playlist":
                var jobs = JsonFile.Read<Job[]>(Path.Combine(directory, "playlist.json"));
                if (jobs.Length is 0 or > 256) throw new DataError("error.queue");
                foreach (var job in jobs)
                {
                    _validateJob(job);
                    if (job.RouteId?.StartsWith("routes/", StringComparison.Ordinal) == true &&
                        !manifest.Files.ContainsKey(job.RouteId)) throw new DataError("route.missing");
                }
                foreach (var file in manifest.Files.Keys.Where(f => f != "playlist.json"))
                    _ = CheckStored(JsonFile.Read<Route>(Path.Combine(directory, file)));
                break;
        }
    }

    public Job[] Playlist(string id)
    {
        foreach (var (item, directory) in Workshop.Active("playlist"))
        {
            if (item.Manifest.Id != id) continue;
            var jobs = JsonFile.Read<Job[]>(Path.Combine(directory, "playlist.json"));
            return jobs.Select(j => j.RouteId?.StartsWith("routes/", StringComparison.Ordinal) == true
                ? j with { RouteId = PackageKey("workshop-" + id, j.RouteId[7..]) } : j).ToArray();
        }
        throw new DataError("pack.missing");
    }

    public void SelectMap(string id)
    {
        if (!Supported(id)) throw new DataError("atlas.invalid");
        if (Workshop.Active("map").Any()) throw new DataError("atlas.workshop");
        if (id == _localMap) return;
        var previous = _localMap;
        try
        {
            _localMap = id;
            Directory.CreateDirectory(_atlasDirectory);
            Reload();
            if (File.Exists(AtlasConfig) && MapPath == null) throw new DataError("atlas.invalid");
            JsonFile.Save(SelectedFile, id);
        }
        catch
        {
            _localMap = previous;
            Reload();
            throw;
        }
    }

    public void Reload()
    {
        _navMeshes.Clear();
        PreferredRoute = null;
        Atlas = new(Id: _localMap);
        MapPath = null;
        var selected = Workshop.Active("map").LastOrDefault();
        if (selected.Item != null)
        {
            Atlas = ReadAtlas(selected.Directory, selected.Item.Hash);
            MapPath = Path.Combine(selected.Directory, "atlas.png");
        }
        else if (File.Exists(AtlasConfig))
        {
            try
            {
                var local = JsonFile.Read<LocalAtlas>(AtlasConfig);
                if (local.Data?.Id != _localMap) throw new DataError("atlas.invalid");
                PreferredRoute = local.PreferredRoute;
                string? path = PackFiles.ValidName(local.Image) ? Path.Combine(_atlasDirectory, local.Image) : null;
                MapPath = File.Exists(path) ? path : null;
                Atlas = ValidateAtlas(local.Data) with { HasImage = MapPath != null };
            }
            catch (Exception e) when (e is JsonException or DataError or IOException)
            {
                MapPath = null;
                _log.Add("atlas.invalid");
            }
        }
        var visual = Workshop.Active("visual").LastOrDefault();
        VisualRoot = Path.Combine(visual.Item != null ? visual.Directory : _content, "visual");
        _library.Clear();
        LoadRoutes(Path.Combine(_content, "routes"), RouteSource.Builtin, "builtin");
        foreach (var (pack, directory) in Workshop.Active("route").Concat(Workshop.Active("playlist")))
            LoadRoutes(Path.Combine(directory, "routes"), RouteSource.Workshop, "workshop-" + pack.Manifest.Id);
        LoadRoutes(_routes, RouteSource.Local, "");
        foreach (var atlas in Atlases().Where(item => item.HasImage))
        {
            string folder = Path.Combine(_home, "maps", atlas.Id);
            string file = Path.Combine(folder, $"departures.{_locale}.json");
            if (_locale == "zh-CN" && !File.Exists(file)) file = Path.Combine(folder, "departures.json");
            if (!File.Exists(file)) continue;
            try
            {
                var origins = JsonFile.Read<BossDepartures>(file);
                if ((origins.Locale ?? "zh-CN") != _locale) continue;
                foreach (var (id, item) in _library.Where(kv => kv.Value.Source == RouteSource.Local).ToArray())
                    _library[id] = (origins.Resolve(item.Route, atlas), item.Source, item.Path, item.Hash);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or DataError)
            {
                _log.Add("nav.departuresInvalid", atlas.Id);
            }
        }
    }

    private void CheckLocale(Route route)
    {
        if (!string.IsNullOrEmpty(route.Points[0].BossName) && route.ClientLocale != _locale)
            throw new DataError("pack.compatibility");
    }

    private Route CheckStored(Route route)
    {
        if (!Supported(route.MapId) || string.IsNullOrWhiteSpace(route.MapVersion)) throw new DataError("route.version");
        // Stored routes may target a different revision. Exact dimensions are checked when selected for use.
        var valid = route.Checked(new(route.MapId, route.MapVersion, 32768, 32768, 100));
        CheckLocale(valid);
        return valid;
    }

    private static string PackageKey(string prefix, string relative)
    {
        var name = relative.Replace('/', Path.DirectorySeparatorChar);
        return prefix + "-" + Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(name)))[..12];
    }

    private void LoadRoutes(string folder, RouteSource source, string prefix)
    {
        if (!Directory.Exists(folder)) return;
        foreach (string path in Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories))
        {
            try
            {
                var bytes = File.ReadAllBytes(path);
                using var stream = new MemoryStream(bytes, writable: false);
                var raw = JsonSerializer.Deserialize<Route>(stream, JsonFile.Options) ?? throw new DataError("route.invalid");
                var digest = source == RouteSource.Local ? Convert.ToHexStringLower(SHA256.HashData(bytes)) : "";
                var id = source == RouteSource.Local ? Path.GetFileNameWithoutExtension(path)
                    : PackageKey(prefix, Path.GetRelativePath(folder, path));
                if (!PackFiles.ValidName(Path.GetFileNameWithoutExtension(path))) throw new DataError("route.invalid");
                var route = CheckStored(raw) with { Id = id, BaseHash = null };
                if (!_library.TryAdd(id, (route, source, path, digest))) _log.Add("route.duplicate", raw.Name);
            }
            catch (Exception ex) when (ex is DataError or JsonException or IOException)
            {
                _log.Add("route.invalid", Path.GetFileName(path));
            }
        }
    }

    private sealed record ReliefNodes(KiboSite[] Teleports);

    public List<ConvertedLine> ConvertRoutes(string source, string fallbackMap, CancellationToken cancel = default) =>
        RouteConversion.Read(source, fallbackMap, id =>
        {
            var atlas = AssetsFor(id).Atlas;
            var origins = _library.Values.Where(v => v.Source == RouteSource.Builtin && v.Route.MapId == id &&
                    v.Route.MapVersion == atlas.Version && v.Route.ClientLocale == _locale)
                .Select(v => v.Route.Points[0]).Where(p => p.BossName != null && p.Teleport.HasValue).ToArray();
            string path = Path.Combine(_content, "kibo", "v1", $"relief-{id}.json");
            var nodes = File.Exists(path) ? JsonFile.Read<ReliefNodes>(path).Teleports : [];
            return new(atlas, origins, nodes.Where(n => n.Teleportable)
                .Select(n => new WorldPoint(n.X * atlas.MetersPerPixel, n.Y * atlas.MetersPerPixel)).ToArray());
        }, cancel);

    public RouteSummary[] Routes() => _library.Values.OrderBy(x => x.Route.Name)
        .Select(x => new RouteSummary(x.Route.Id, x.Route.Name, x.Route.Revision, x.Source, x.Route.Points.Length,
            x.Route.MapVersion, x.Route.MapId, x.Route.Flight, x.Route.PreviewOnly,
            x.Route.Flight && x.Route.Points[0].Teleport == null)).ToArray();

    public Route Get(string id, bool editing = false)
    {
        if (!_library.TryGetValue(id, out var item)) throw new DataError("route.missing");
        return editing && item.Source == RouteSource.Local ? item.Route with { BaseHash = item.Hash } : item.Route;
    }

    private void CheckUnchanged(string path, string hash)
    {
        if (File.Exists(path) && hash == PackFiles.Digest(path)) return;
        Reload();
        throw new DataError("route.revision");
    }

    public Route Save(Route route, bool asCopy)
    {
        var valid = route.Checked(AssetsFor(route.MapId).Atlas);
        CheckLocale(valid);
        bool existing = _library.TryGetValue(valid.Id ?? "", out var item);
        bool updating = existing && item.Source == RouteSource.Local && !asCopy;
        if (updating) CheckUnchanged(item.Path, item.Hash);
        if (updating && (valid.Revision != item.Route.Revision || valid.BaseHash != item.Hash))
            throw new DataError("route.revision");
        if (!existing && !asCopy && !string.IsNullOrWhiteSpace(valid.Id)) throw new DataError("route.missing");
        string key = updating ? item.Route.Id : Guid.NewGuid().ToString("N");
        string name = valid.Name;
        if (!updating)
        {
            var names = _library.Values.Select(v => v.Route.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (int i = 2; names.Contains(name); i++) name = valid.Name[..Math.Min(90, valid.Name.Length)] + $" ({i})";
        }
        var saved = valid with { Id = key, Name = name, BaseHash = null, Revision = updating ? item.Route.Revision + 1 : 1 };
        string path = updating ? item.Path : Path.Combine(_routes, key + ".json");
        JsonFile.Save(path, saved);
        _library[key] = (saved, RouteSource.Local, path, PackFiles.Digest(path));
        return Get(key, editing: true);
    }

    public void Delete(string id, string? baseHash)
    {
        if (!_library.TryGetValue(id, out var selected) || selected.Source != RouteSource.Local)
            throw new DataError("route.readOnly");
        CheckUnchanged(selected.Path, selected.Hash);
        if (selected.Hash != baseHash) throw new DataError("route.revision");
        var trash = Directory.CreateDirectory(Path.Combine(_home, "trash")).FullName;
        File.Move(selected.Path, Path.Combine(trash, Guid.NewGuid().ToString("N") + ".json"));
        _library.Remove(id);
    }

    public void Export(string id, string destination)
    {
        var route = Get(id);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(route, JsonFile.Options);
        string digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var spec = new PackManifest("route-" + Convert.ToHexStringLower(SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(id)))[..24], $"1.0.{route.Revision}", route.Name, "local",
            "route", GameId, _version.ToString(3), route.MapId, new() { ["routes/path.json"] = digest }, route.ClientLocale);
        PackFiles.Archive(destination, spec, _ => new MemoryStream(bytes, false));
    }

    public void ExportPlaylist(Job[] jobs, string destination)
    {
        if (jobs.Length is 0 or > 256) throw new DataError("error.queue");
        var members = new Dictionary<string, byte[]>();
        var names = new Dictionary<string, string>();
        var bound = new List<Job>();
        string locale = "common";
        foreach (var job in jobs)
        {
            _validateJob(job);
            if (string.IsNullOrEmpty(job.RouteId)) { bound.Add(job); continue; }
            if (!names.TryGetValue(job.RouteId, out string? file))
            {
                file = $"routes/{names.Count + 1:D3}.json";
                names.Add(job.RouteId, file);
                var route = Get(job.RouteId) with { Id = Path.GetFileNameWithoutExtension(file) };
                if (route.ClientLocale != "common") locale = route.ClientLocale;
                members.Add(file, JsonSerializer.SerializeToUtf8Bytes(route, JsonFile.Options));
            }
            bound.Add(job with { RouteId = file });
        }
        members.Add("playlist.json", JsonSerializer.SerializeToUtf8Bytes(bound, JsonFile.Options));
        var hashes = members.ToDictionary(p => p.Key, p => Convert.ToHexStringLower(SHA256.HashData(p.Value)));
        string title = Path.GetFileNameWithoutExtension(destination);
        var digest = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { title, hashes }, JsonFile.Options));
        var spec = new PackManifest("playlist-" + Convert.ToHexStringLower(digest)[..24], "1.0.0", title,
            "local", "playlist", GameId, _version.ToString(3), bound.Where(j => j.Plugin == "patrol").Any() && jobs.Where(j => j.Plugin == "patrol")
                .Select(j => Get(j.RouteId).MapId).Distinct().Count() == 1
                ? Get(jobs.First(j => j.Plugin == "patrol").RouteId).MapId : "", hashes, locale);
        PackFiles.Validate(spec, GameId, _version, _locale);
        PackFiles.Archive(destination, spec, name => new MemoryStream(members[name], false));
    }

    public AtlasInfo ImportMap(string path, double metersPerPixel, string version)
    {
        if (Workshop.Active("map").Any()) throw new DataError("atlas.workshop");
        var bytes = File.ReadAllBytes(path);
        using var image = Cv2.ImDecode(bytes, ImreadModes.Color);
        if (image.Empty() || image.Width > 32768 || image.Height > 32768) throw new DataError("atlas.invalid");
        return StoreImage(_localMap, bytes, image, metersPerPixel, version);
    }

    public void InstallDownload(string id, byte[] png)
    {
        if (!Supported(id)) throw new DataError("atlas.invalid");
        if (Workshop.Active("map").Any()) throw new DataError("atlas.workshop");
        var defaults = new AtlasInfo(Id: id);
        StoreImage(id, png, null, defaults.MetersPerPixel, defaults.Version);
    }

    private AtlasInfo StoreImage(string id, byte[] bytes, Mat? image, double metersPerPixel, string version)
    {
        var directory = Directory.CreateDirectory(Path.Combine(_home, "maps", id)).FullName;
        string imageName = Convert.ToHexStringLower(SHA256.HashData(bytes)) + ".png";
        string destination = Path.Combine(directory, imageName);
        if (image == null || !File.Exists(destination))
        {
            string temp = destination + "." + Guid.NewGuid().ToString("N");
            try
            {
                if (image == null || bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
                    File.WriteAllBytes(temp, bytes);
                else File.WriteAllBytes(temp, image.ToBytes(".png"));
                File.Move(temp, destination, true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        var info = new AtlasInfo(Id: id, HasImage: true);
        if (image != null) info = info with { Width = image.Width, Height = image.Height };
        return SaveAtlas(info, imageName, metersPerPixel, version);
    }

    public AtlasInfo Calibrate(double metersPerPixel, string version)
    {
        if (Workshop.Active("map").Any()) throw new DataError("atlas.workshop");
        return SaveAtlas(Atlas, Path.GetFileName(MapPath) ?? "", metersPerPixel, version);
    }

    private AtlasInfo SaveAtlas(AtlasInfo atlas, string filename, double metersPerPixel, string version)
    {
        if (string.IsNullOrWhiteSpace(version) || version.Length > 64 || !(metersPerPixel > 0))
            throw new DataError("atlas.invalid");
        var info = atlas with { Version = version.Trim(), MetersPerPixel = Math.Clamp(metersPerPixel, .001, 100),
            Revision = Guid.NewGuid().ToString("N") };
        if (info.Id != _localMap)
        {
            var config = Path.Combine(_home, "maps", info.Id, "active.json");
            var preferred = File.Exists(config) ? JsonFile.Read<LocalAtlas>(config).PreferredRoute : null;
            JsonFile.Save(config, new LocalAtlas(info, filename, preferred));
            return info;
        }
        JsonFile.Save(AtlasConfig, new LocalAtlas(info, filename, PreferredRoute));
        MapPath = string.IsNullOrEmpty(filename) ? null : Path.Combine(_atlasDirectory, filename);
        Atlas = info;
        return Atlas;
    }
}
