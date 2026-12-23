using System.IO.Compression;
using System.Runtime.InteropServices;

namespace Apap.Games.AzurPromilia;

public sealed partial class NavMeshPack
{
    // Local WebView only. No navigation links, geometry or on-disk export.
    public object? LocalSurface(AtlasInfo atlas, CancellationToken cancel)
    {
        if (Layers is not { } grid || !grid.Matches(atlas) || MapId != atlas.Id) return null;
        var nw = WorldToScene(atlas, new(0, 0));
        int left = (int)Math.Floor(nw.X), top = (int)Math.Ceiling(nw.Y);
        int cols = (int)Math.Ceiling(atlas.Width / Scale) + 3;
        int rows = (int)Math.Ceiling(atlas.Height / Scale) + 3;
        if (cols is < 3 or > 4096 || rows is < 3 or > 4096) return null;
        var values = new short[cols * rows];
        Array.Fill(values, short.MinValue);
        const int n = Cell.TileSize;
        var min = new Cell(left, top - rows + 1).Tile;
        var max = new Cell(left + cols - 1, top).Tile;
        for (int tz = min.Z; tz <= max.Z; tz++)
        for (int tx = min.X; tx <= max.X; tx++)
        {
            cancel.ThrowIfCancellationRequested();
            var tile = grid.ReadSurfaceTile(new(tx, tz));
            for (int i = 0; i < tile.Length; i++)
            {
                int x = tx * n + i % n - left, y = top - (tz * n + i / n);
                if ((uint)x < cols && (uint)y < rows)
                    values[y * cols + x] = LayerGrid.Surface(tile[i]);
            }
        }
        using var bytes = new MemoryStream();
        using (var gzip = new GZipStream(bytes, CompressionLevel.Fastest, true))
            gzip.Write(MemoryMarshal.AsBytes(values.AsSpan()));
        return new { cols, rows, left, top, scale = Scale, ox = OriginX, oz = OriginZ,
            mpp = atlas.MetersPerPixel, gzip = bytes.ToArray() };
    }
}
