using System.Buffers.Binary;
using System.Security.Cryptography;
using Apap.Core;
using OpenCvSharp;

namespace Apap.Games.AzurPromilia;

public sealed record AtlasProgress(string Phase, int Count = 0);

public static class AtlasDownload
{
    private const int Side = 8192, Tile = 256, Columns = Side / Tile;
    private const string Wiki = "https://wiki-dev-patch-oss.oss-cn-hangzhou.aliyuncs.com/res/ap/map";
    private const string Release = "https://github.com/xeKapw/AzurPromilia-AutoPilot/releases/download/obt";
    private static readonly HttpClient Tiles = new() { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 1024 * 1024 };
    private static readonly HttpClient Whole = new() { Timeout = TimeSpan.FromMinutes(5), MaxResponseContentBufferSize = 256 * 1024 * 1024 };

    public static async Task<byte[]> FetchAsync(string root, string id, string source, Action<AtlasProgress> report, CancellationToken cancel)
    {
        if (!GameLibrary.Supported(id) || source is not ("auto" or "github")) throw new DataError("atlas.invalid");
        var (key, hash) = id == "felis"
            ? ("fls", "19ac28a023b153c38a7d1bbd7f2f374835c78c43b7a3ae317a1cad06b4d510c3")
            : ("xysg", "d59f8017e541cdf24eb73762a218ab3b8e1f47b5d144f7793fe3d1f993d3ea50");
        if (source == "auto")
        {
            var cache = Path.Combine(root, "cache", "tiles", key);
            try
            {
                Directory.CreateDirectory(cache);
                using var image = await Assemble(cache, key, report, cancel);
                return Verify(image, hash, report, cancel);
            }
            catch (DataError e) when (e.Key == "atlas.digest")
            {
                for (int i = 0; i < Columns * Columns; i++) File.Delete(Path.Combine(cache, $"{i}.png"));
            }
            catch (DataError e) when (e.Key == "atlas.network") { }
        }
        cancel.ThrowIfCancellationRequested();
        report(new("atlas.github"));
        var bytes = await Get(Whole, $"{Release}/{id.Replace('-', '_')}.png", cancel);
        using var full = Decode(bytes, Side) ?? throw new DataError("atlas.digest");
        return Verify(full, hash, report, cancel);
    }

    private static async Task<byte[]> Get(HttpClient client, string url, CancellationToken cancel)
    {
        try { return await client.GetByteArrayAsync(url, cancel); }
        catch (Exception e) when (!cancel.IsCancellationRequested && e is HttpRequestException or OperationCanceledException)
        {
            throw new DataError("atlas.network", e);
        }
    }

    private static Mat? Decode(byte[] data, int side)
    {
        if (data.Length < 24 || !data.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(16)) != side ||
            BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(20)) != side) return null;
        try
        {
            var image = Cv2.ImDecode(data, ImreadModes.Color);
            if (image.Width == side && image.Height == side) return image;
            image.Dispose();
        }
        catch (OpenCVException) { }
        return null;
    }

    private static async Task<Mat> ReadTile(string path, string url, CancellationToken cancel)
    {
        if (File.Exists(path) && new FileInfo(path).Length <= Tiles.MaxResponseContentBufferSize &&
            Decode(await File.ReadAllBytesAsync(path, cancel), Tile) is { } cached) return cached;
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                var bytes = await Get(Tiles, url, cancel);
                var tile = Decode(bytes, Tile) ?? throw new DataError("atlas.network");
                try { await File.WriteAllBytesAsync(path, bytes, cancel); }
                catch { tile.Dispose(); throw; }
                return tile;
            }
            catch (DataError) when (attempt < 3) { await Task.Delay(350 << attempt, cancel); }
        }
    }

    private static async Task<Mat> Assemble(string cache, string key, Action<AtlasProgress> report, CancellationToken cancel)
    {
        int done = 0;
        report(new("atlas.tiles"));
        var image = new Mat(Side, Side, MatType.CV_8UC3);
        try
        {
            var options = new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = cancel };
            await Parallel.ForEachAsync(Enumerable.Range(0, Columns * Columns), options, async (i, token) =>
            {
                int x = i % Columns, y = i / Columns;
                string url = $"{Wiki}/{key}/1.0/G/7/tile-{x - 16}_{y - 16}.png";
                using var tile = await ReadTile(Path.Combine(cache, $"{i}.png"), url, token);
                lock (image)
                {
                    using var region = new Mat(image, new Rect(x * Tile, y * Tile, Tile, Tile));
                    tile.CopyTo(region);
                    report(new("atlas.tiles", ++done));
                }
            });
            return image;
        }
        catch { image.Dispose(); throw; }
    }

    private static byte[] Verify(Mat image, string hash, Action<AtlasProgress> report, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        report(new("atlas.verify"));
        // The catalog hashes row-major RGB pixels, independent of PNG compression.
        Cv2.CvtColor(image, image, ColorConversionCodes.BGR2RGB);
        if (Convert.ToHexStringLower(SHA256.HashData(image.AsSpan<byte>())) != hash) throw new DataError("atlas.digest");
        cancel.ThrowIfCancellationRequested();
        Cv2.CvtColor(image, image, ColorConversionCodes.RGB2BGR);
        return image.ToBytes(".png");
    }
}
