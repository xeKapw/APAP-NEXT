using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Apap.Core;

namespace Apap.Games.AzurPromilia;

public sealed record CursorItem(string Id, string No, string Name, string[] Variants);
public sealed record CursorList(CursorItem[] Items, bool Offline);

public sealed partial class KiboResources
{
    private const string Wiki = "https://wiki.biligame.com/ap/";
    private const string Query = Wiki + "api.php?action=query&format=json&";
    private const string Cards = Wiki + "%E5%A5%87%E6%B3%A2%E4%B8%80%E8%A7%88";
    private static readonly HttpClient Web = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All,
        MaxConnectionsPerServer = 5
    }) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = MaxPicture };
    private sealed record CursorIndex(CursorItem[] Items, Dictionary<string, string> Urls);
    private readonly SemaphoreSlim _catalogLock = new(1, 1);
    private readonly SemaphoreSlim _downloads = new(4, 4);
    private volatile CursorIndex? _cursors;
    private DateTime _updated;
    private bool _localUrls;

    [GeneratedRegex(@"^Tex_icon_pet_((?:ys[0-9]{0,2})?[0-9]{6})_sprite\.png\z", RegexOptions.IgnoreCase)]
    private static partial Regex SpriteName();
    [GeneratedRegex("""Tex_icon_pet_([0-9]{6})\.png[^>]*>\s*<span class="kibo-name">([^<]{1,100})</span>\s*<span class="kibo-number">NO\.([0-9]{1,5})([a-z]*)</span>""", RegexOptions.IgnoreCase)]
    private static partial Regex Card();

    private static bool ImageUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
        uri.Host == "patchwiki.biligame.com" && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        uri.AbsolutePath.StartsWith("/images/ap/", StringComparison.Ordinal) &&
        uri.AbsolutePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase);

    private static async Task<byte[]> Fetch(string url, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Referrer = new Uri(Wiki);
        request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) APAP-NEXT/0.1");
        using var response = await Web.SendAsync(request, cancel).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync(cancel).ConfigureAwait(false);
    }

    private static async Task<Dictionary<string, string>> FetchUrls(CancellationToken cancel)
    {
        var urls = new Dictionary<string, string>();
        string continuation = "";
        for (int page = 0; ; page++)
        {
            if (page >= 12) throw new InvalidDataException();
            string url = Query + "list=allimages&aiprefix=Tex_icon_pet_&ailimit=500" + continuation;
            using var doc = JsonDocument.Parse(await Fetch(url, cancel));
            var root = doc.RootElement;
            foreach (var entry in root.GetProperty("query").GetProperty("allimages").EnumerateArray())
            {
                var match = SpriteName().Match(entry.GetProperty("name").GetString() ?? "");
                if (!match.Success) continue;
                string? link = entry.GetProperty("url").GetString();
                if (ImageUrl(link)) urls[match.Groups[1].Value.ToLowerInvariant()] = link!;
            }
            if (!root.TryGetProperty("continue", out var next)) break;
            continuation = "&aicontinue=" + Uri.EscapeDataString(next.GetProperty("aicontinue").GetString() ?? "")
                + "&continue=" + Uri.EscapeDataString(next.GetProperty("continue").GetString() ?? "");
        }

        if (urls.Count == 0) throw new InvalidDataException();
        return urls;
    }

    private static CursorIndex MatchCards(string html, Dictionary<string, string> urls)
    {
        var variants = urls.Keys.GroupBy(id => id[^6..]).Where(group => urls.ContainsKey(group.Key))
            .ToDictionary(group => group.Key, group => group.OrderBy(id => id.Length)
                .ThenBy(id => id, StringComparer.Ordinal).ToArray());
        var items = Card().Matches(html).Select(m => m.Groups)
            .Where(g => variants.ContainsKey(g[1].Value)).DistinctBy(g => g[1].Value)
            .OrderBy(g => int.Parse(g[3].Value)).ThenBy(g => g[4].Value, StringComparer.OrdinalIgnoreCase)
            .Select(g => new CursorItem(g[1].Value, int.Parse(g[3].Value) + g[4].Value.ToUpperInvariant(),
                WebUtility.HtmlDecode(g[2].Value).Trim(), variants[g[1].Value])).ToArray();
        if (items.Length == 0) throw new InvalidDataException();
        return new(items, urls);
    }

    private static bool ConnectionError(Exception ex) => Missing(ex) || ex is HttpRequestException or
        InvalidDataException or KeyNotFoundException or InvalidOperationException or OperationCanceledException;

    private static CursorIndex? ReadIndex(string root, string file)
    {
        try
        {
            if (!Allowed(root, file) || new FileInfo(file).Length > MaxPicture) return null;
            var index = JsonFile.Read<CursorIndex>(file);
            if (index.Urls != null && index.Items is { Length: > 0 } &&
                index.Items.All(i => i is { Id.Length: 6, Variants.Length: > 0, Name: not null, No: not null }
                    && i.Variants[0] == i.Id && i.Variants.All(v => v != null && v.EndsWith(i.Id, StringComparison.Ordinal)
                        && SpriteName().IsMatch("Tex_icon_pet_" + v + "_sprite.png") && ImageUrl(index.Urls.GetValueOrDefault(v)))))
                return index;
        }
        catch (Exception ex) when (Missing(ex) || ex is DataError) { /* Try the next source. */ }
        return null;
    }

    private static CursorIndex? LocalIndex(string root, string bundledRoot, string file, out DateTime updated)
    {
        updated = DateTime.MinValue;
        if (ReadIndex(root, file) is { } cached)
        {
            try { updated = File.GetLastWriteTimeUtc(file); }
            catch (Exception ex) when (Missing(ex)) { /* Refresh the cached index. */ }
            return cached;
        }
        return ReadIndex(root, Path.Combine(root, "kibo", "v1", "cursors.json"))
            ?? ReadIndex(bundledRoot, Path.Combine(bundledRoot, "kibo", "v1", "cursors.json"));
    }

    public async Task<CursorList> CursorCatalog(string root, string bundledRoot, bool refresh, CancellationToken cancel)
    {
        await _catalogLock.WaitAsync(cancel);
        try
        {
            string file = Path.Combine(root, "cache", "cursors", "catalog.json");
            _cursors ??= LocalIndex(root, bundledRoot, file, out _updated);
            if (!refresh && _cursors != null && DateTime.UtcNow - _updated < TimeSpan.FromHours(1))
                return new(_cursors.Items, _localUrls);
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                deadline.CancelAfter(TimeSpan.FromSeconds(35));
                string html = Encoding.UTF8.GetString(await Fetch(Cards, deadline.Token));
                Dictionary<string, string> urls;
                try { urls = await FetchUrls(deadline.Token); }
                catch (Exception ex) when (!cancel.IsCancellationRequested && ConnectionError(ex) && _cursors != null)
                {
                    // BWIKI can serve the list and PNGs even when its MediaWiki API is unavailable.
                    _cursors = MatchCards(html, _cursors.Urls);
                    _updated = DateTime.UtcNow;
                    _localUrls = true;
                    return new(_cursors.Items, true);
                }
                _cursors = MatchCards(html, urls);
                _updated = DateTime.UtcNow;
                _localUrls = false;
            }
            catch (Exception ex) when (!cancel.IsCancellationRequested && ConnectionError(ex))
            {
                _updated = DateTime.UtcNow;
                _localUrls = true;
                return new(_cursors?.Items ?? [], true);
            }
            try { JsonFile.Save(file, _cursors); }
            catch (Exception ex) when (Missing(ex)) { /* Keep the live catalog in memory. */ }
            return new(_cursors.Items, false);
        }
        finally { _catalogLock.Release(); }
    }

    private static async Task<string?> LookupSprite(string id, CancellationToken cancel)
    {
        using var doc = JsonDocument.Parse(await Fetch(Query + "titles=File%3ATex_icon_pet_" + id +
            "_sprite.png&prop=imageinfo&iiprop=url%7Csize&iilimit=1", cancel));
        foreach (var page in doc.RootElement.GetProperty("query").GetProperty("pages").EnumerateObject())
            if (page.Value.TryGetProperty("imageinfo", out var info) && info.GetArrayLength() > 0)
                return info[0].GetProperty("url").GetString();
        return null;
    }

    private static bool SpriteSheet(byte[] bytes)
    {
        if (bytes.Length < 45 || !bytes.AsSpan().StartsWith(PngMagic) ||
            !bytes.AsSpan(12, 4).SequenceEqual("IHDR"u8) || !bytes.AsSpan(^8..^4).SequenceEqual("IEND"u8)) return false;
        int width = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16));
        int height = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20));
        return height is > 0 and <= 512 && width > 0 && width % height == 0 && width / height <= 64;
    }

    private static bool ValidSprite(string id) => id.Length is >= 6 and <= 10 &&
        SpriteName().IsMatch("Tex_icon_pet_" + id + "_sprite.png");

    private static void CacheSheet(string root, string path, byte[] bytes)
    {
        string folder = Path.GetDirectoryName(path)!;
        if (!Regular(root) || Directory.Exists(Path.Combine(root, "cache")) && !Regular(Path.Combine(root, "cache"))) return;
        Directory.CreateDirectory(folder);
        if (!Regular(folder)) return;
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, true);
            long total = 0;
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.png")
                .Where(f => !f.Attributes.HasFlag(FileAttributes.ReparsePoint) && ValidSprite(Path.GetFileNameWithoutExtension(f.Name)))
                .OrderByDescending(f => f.LastWriteTimeUtc))
                if ((total += file.Length) > 64 * 1024 * 1024) file.Delete();
        }
        finally { File.Delete(temp); }
    }

    public async Task<byte[]?> CursorSprite(string root, string bundledRoot, string id, CancellationToken cancel)
    {
        if (!ValidSprite(id)) return null;
        string path = Path.Combine(root, "cache", "cursors", id + ".png");
        await _downloads.WaitAsync(cancel);
        try
        {
            try
            {
                if (Allowed(root, path) && ReadPicture(path) is { } cached && SpriteSheet(cached)) return cached;
            }
            catch (Exception ex) when (Missing(ex)) { /* An absent cache entry can be fetched again. */ }
            // An equipped character can be drawn before the picker opens.
            var index = _cursors ?? LocalIndex(root, bundledRoot, Path.Combine(root, "cache", "cursors", "catalog.json"), out _);
            string? link = index?.Urls.GetValueOrDefault(id) ?? await LookupSprite(id, cancel);
            if (!ImageUrl(link)) return null;
            var bytes = await Fetch(link!, cancel);
            if (!SpriteSheet(bytes)) return null;
            try { CacheSheet(root, path, bytes); }
            catch (Exception ex) when (Missing(ex)) { /* A read-only cache need not prevent a preview. */ }
            return bytes;
        }
        catch (Exception ex) when (!cancel.IsCancellationRequested && ConnectionError(ex)) { return null; }
        finally { _downloads.Release(); }
    }
}
