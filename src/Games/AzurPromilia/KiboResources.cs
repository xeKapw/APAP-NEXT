using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Apap.Core;

namespace Apap.Games.AzurPromilia;

public sealed record KiboEvidence(string Url, DateTimeOffset Time, string Reason, double X, double Y, bool World);
public sealed record KiboInfo(KiboSite[] Sites, KiboEvidence[] Evidence, string RouteName, string Source,
    long? RunId, int Observations, KiboAnchor? Habitat = null, string? Association = null);

/// <summary>Only local catalog coordinates and explicitly matched archive entries are exposed to WebView.</summary>
public sealed partial class KiboResources
{
    private const string Host = "https://atlas.next.invalid/kibo/";
    private const int MaxPicture = 4 * 1024 * 1024;
    private readonly Dictionary<string, (AtlasInfo Atlas, DateTime Modified, KiboMap Data)> _maps = [];
    private readonly Dictionary<string, byte[]> _evidence = [];
    private readonly Queue<string> _order = [];
    private int _retainedBytes;

    private sealed record Document(string MapId, string Version, int SourceWidth, int SourceHeight, KiboSite[] Sites);
    private sealed record Mark(string Kind, bool InWorld);
    private sealed record Observed(Mark Hit, string Track);
    private sealed record Shot(string File, string MapId, long Run, DateTimeOffset Time,
        WorldPoint Position, string Reason, string Sha256, Observed[] Hits);

    private static bool Missing(Exception ex) => ex is IOException or UnauthorizedAccessException or
        JsonException or ArgumentException or NotSupportedException;

    private static bool Regular(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;

    private static bool Allowed(string root, string file)
    {
        if (!File.Exists(file)) return false;
        string full = Path.GetFullPath(file);
        string home = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (!full.StartsWith(home + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
        for (string? check = full; check != null && !check.Equals(home, StringComparison.OrdinalIgnoreCase);
             check = Path.GetDirectoryName(check))
            if (!Regular(check)) return false;
        return true;
    }

    private static string? Portrait(string root, string id, string? bundledRoot = null)
    {
        if (id is not { Length: 6 } || !id.All(char.IsAsciiDigit)) return null;
        string local = Path.Combine(root, "kibo", "v1", "portraits", id + ".png");
        if (Allowed(root, local)) return local;
        if (!string.IsNullOrEmpty(bundledRoot))
        {
            string bundled = Path.Combine(bundledRoot, "kibo", "v1", "portraits", id + ".png");
            if (Allowed(bundledRoot, bundled)) return bundled;
        }
        return null;
    }

    public KiboMap Catalog(string root, AtlasInfo atlas, string? bundledRoot = null)
    {
        var empty = new KiboMap(atlas.Id, "", []);
        if (atlas.Id is not ("felis" or "sprout-valley") || !double.IsFinite(atlas.MetersPerPixel) ||
            atlas.MetersPerPixel <= 0) return empty;
        try
        {
            string file = Path.Combine(root, "kibo", "v1", atlas.Id + ".json");
            if (!Allowed(root, file))
            {
                if (string.IsNullOrEmpty(bundledRoot)) return empty;
                file = Path.Combine(bundledRoot, "kibo", "v1", atlas.Id + ".json");
                if (!Allowed(bundledRoot, file)) return empty;
            }
            if (new FileInfo(file).Length > 8 * 1024 * 1024) return empty;
            var modified = File.GetLastWriteTimeUtc(file);
            lock (_gate)
                if (_maps.TryGetValue(file, out var cached) && cached.Atlas == atlas && cached.Modified == modified)
                    return cached.Data;
            var data = JsonSerializer.Deserialize<Document>(File.ReadAllBytes(file), JsonSerializerOptions.Web);
            if (data == null || data.MapId != atlas.Id || data.Sites == null ||
                data.SourceWidth != atlas.Width || data.SourceHeight != atlas.Height) return empty;
            var portraits = new Dictionary<string, string?>();
            var sites = new List<KiboSite>();
            foreach (var site in data.Sites)
            {
                if (site == null || string.IsNullOrEmpty(site.Id) || string.IsNullOrEmpty(site.Label) ||
                    site.Kind is not ("boss" or "special" or "egg") || site.Species == null ||
                    site.X < 0 || site.Y < 0 || site.X >= atlas.Width || site.Y >= atlas.Height) continue;
                var species = new List<KiboSpecies>();
                foreach (var item in site.Species)
                {
                    if (item == null || string.IsNullOrEmpty(item.Id) || string.IsNullOrEmpty(item.Name)) continue;
                    if (!portraits.TryGetValue(item.Id, out var url))
                        portraits[item.Id] = url = Portrait(root, item.Id, bundledRoot) == null ? null :
                            Host + "portraits/" + item.Id + ".png";
                    species.Add(item with { Portrait = url, Time = item.Time ?? "",
                        Probability = item.Probability is >= 0 and <= 100 ? item.Probability : null });
                }
                sites.Add(site with { X = site.X * atlas.MetersPerPixel, Y = site.Y * atlas.MetersPerPixel,
                    Species = [.. species] });
            }
            var map = new KiboMap(atlas.Id, data.Version ?? "", [.. sites]);
            lock (_gate) _maps[file] = (atlas, modified, map);
            return map;
        }
        catch (Exception e) when (Missing(e)) { return empty; }
    }

    private static KiboSite[] Nearby(KiboMap catalog, Discovery d, string kind)
    {
        var near = catalog.Sites.Where(s => s.Kind == kind)
            .Select(s => (Site: s, Meters: d.Position.DistanceTo(new(s.X, s.Y))))
            .Where(x => x.Meters <= 31).OrderBy(x => x.Meters).Take(3).ToArray();
        return near.Where(x => x.Meters <= near[0].Meters + 6).Select(x => x.Site).ToArray();
    }

    public KiboInfo Detail(string root, KiboMap catalog, DiscoveryContext? context)
    {
        if (context == null || context.Item.MapId != catalog.MapId) return new([], [], "", "", null, 0);
        var item = context.Item;
        KiboSite[] references = Encounter(item) ? [] : item.Kind switch
        {
            "discovery.special" => Nearby(catalog, item, "special"),
            "discovery.egg" => Nearby(catalog, item, "egg"),
            _ => []
        };
        // Keep habitat rates separate from egg data. They describe nearby spawns only.
        if (item.Kind == "discovery.egg" && !references.Any(site => site.Species.Length > 0))
            references = [.. references, .. Nearby(catalog, item, "special")];
        var evidence = new List<KiboEvidence>();
        if (context.RunId.HasValue && !string.IsNullOrEmpty(context.Track))
        {
            try
            {
                string day = item.Time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                string parent = Path.Combine(root, "minimap-review", day);
                if (Directory.Exists(parent) && Regular(parent))
                {
                    string prefix = context.RunId.Value.ToString(CultureInfo.InvariantCulture) + "-";
                    foreach (var folder in Directory.EnumerateDirectories(parent, prefix + "*").Take(16))
                    {
                        if (!Guid.TryParseExact(Path.GetFileName(folder)[prefix.Length..], "N", out _)) continue;
                        ReadEvidence(root, folder, context, evidence);
                    }
                }
            }
            catch (Exception e) when (Missing(e)) { /* Retain the discovery if an archive is unavailable. */ }
        }
        bool exploring = context.Item.Source.StartsWith(ScanPrefix, StringComparison.Ordinal);
        string source = FarmSource(item) ? "find.farm" : exploring ? "kibo.exploring" : context.RunId.HasValue ? "kibo.automatic" : "kibo.manualSource";
        return new(references, evidence.OrderByDescending(x => x.World)
            .ThenByDescending(x => x.Reason is "kibo.passed" or "kibo.detected").ThenBy(x => x.Time).Take(12)
            .OrderBy(x => x.Time).ToArray(), exploring ? "" : context.RouteName, source, context.RunId, evidence.Count);
    }

    private void ReadEvidence(string root, string folder, DiscoveryContext context, List<KiboEvidence> evidence)
    {
        string list = Path.Combine(folder, "frames.jsonl");
        if (!Allowed(root, list) || new FileInfo(list).Length > 16 * 1024 * 1024) return;
        using var stream = new FileStream(list, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        for (int i = 0; i < 512 && reader.ReadLine() is { } line; i++)
        {
            try
            {
                var shot = JsonSerializer.Deserialize<Shot>(line, JsonSerializerOptions.Web);
                if (shot == null || shot.MapId != context.Item.MapId || shot.Run != context.RunId ||
                    shot.Time.Date != context.Item.Time.Date || shot.Hits == null ||
                    shot.Sha256 is not { Length: 64 } || !shot.Sha256.All(char.IsAsciiHexDigit) ||
                    string.IsNullOrEmpty(shot.File) || !shot.File.EndsWith(".png", StringComparison.Ordinal) ||
                    !shot.File[..^4].All(c => c == '-' || char.IsAsciiDigit(c))) continue;
                var hit = shot.Hits.FirstOrDefault(h => h?.Track == context.Track && h?.Hit?.Kind == context.Item.Kind);
                if (hit == null) continue;
                string path = Path.Combine(folder, shot.File);
                if (!Allowed(root, path) || ReadPng(path) is not { } bytes ||
                    Convert.ToHexString(SHA256.HashData(bytes)) != shot.Sha256) continue;
                lock (_gate)
                {
                    if (_evidence.TryAdd(shot.Sha256, bytes))
                    {
                        _order.Enqueue(shot.Sha256);
                        _retainedBytes += bytes.Length;
                        while (_retainedBytes > 16 * 1024 * 1024 && _order.TryDequeue(out string? oldest))
                            if (_evidence.Remove(oldest, out var removed)) _retainedBytes -= removed.Length;
                    }
                }
                string why = shot.Reason switch
                {
                    "encounter" => "find.encounterPose", "unlocated" => "find.encounterUnknown",
                    "Started" => "kibo.detected", "Passed" => "kibo.passed", "Rejected" => "kibo.rejected",
                    "review" => "kibo.review", "confirmation" => "kibo.confirmation", _ => "kibo.distance"
                };
                evidence.Add(new(Host + "evidence/" + shot.Sha256 + ".png", shot.Time, why,
                    shot.Position.X, shot.Position.Y, hit.Hit.InWorld));
            }
            catch (Exception e) when (Missing(e)) { /* Ignore a partial final line or unavailable individual crop. */ }
        }
    }

    private static ReadOnlySpan<byte> PngMagic => [137, 80, 78, 71, 13, 10, 26, 10];
    private static byte[]? ReadPng(string path)
    {
        if (new FileInfo(path).Length is < 8 or > MaxPicture) return null;
        byte[] bytes = File.ReadAllBytes(path);
        return bytes.AsSpan().StartsWith(PngMagic) ? bytes : null;
    }

    public byte[]? Image(string root, string path, string? bundledRoot = null)
    {
        if (!path.EndsWith(".png", StringComparison.Ordinal)) return null;
        if (path[..^4].Split('/') is not ["", "kibo", var kind, var key]) return null;
        if (kind == "evidence")
            lock (_gate) return _evidence.GetValueOrDefault(key);
        try { return kind == "portraits" && Portrait(root, key, bundledRoot) is { } file ? ReadPng(file) : null; }
        catch (Exception e) when (Missing(e)) { return null; }
    }
}
