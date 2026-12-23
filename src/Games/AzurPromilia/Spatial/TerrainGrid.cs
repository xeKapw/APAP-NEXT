using System.Buffers.Binary;
using Apap.Core;

namespace Apap.Games.AzurPromilia;

public sealed class TerrainGrid
{
    private readonly double _width, _height;
    private readonly int _cols, _rows;
    private readonly byte[] _decimeters;
    private Func<WorldPoint, double?>? _surface;
    private double _step = 5;

    internal TerrainGrid WithSurface(AtlasInfo atlas, NavMeshPack? mesh)
    {
        if (mesh?.Layers is not { } grid || !grid.Matches(atlas) || mesh.MapId != atlas.Id) return this;
        _step = atlas.MetersPerPixel * mesh.Scale;
        _surface = point =>
        {
            var p = mesh.WorldToScene(atlas, point);
            short dm = LayerGrid.Surface(grid.At(Cell.Nearest(p)));
            return dm == short.MinValue ? null : dm / 10d;
        };
        return this;
    }

    private TerrainGrid(double width, double height, int cols, int rows, byte[] decimeters) =>
        (_width, _height, _cols, _rows, _decimeters) = (width, height, cols, rows, decimeters);

    internal static TerrainGrid? Decode(AtlasInfo atlas, int cols, int rows, string encoded)
    {
        try { return Create(atlas, cols, rows, Convert.FromBase64String(encoded)); }
        catch (FormatException) { return null; }
    }

    internal static TerrainGrid? Create(AtlasInfo atlas, int cols, int rows, byte[] decimeters)
    {
        double width = atlas.Width * atlas.MetersPerPixel, height = atlas.Height * atlas.MetersPerPixel;
        if (cols < 2 || rows < 2 || decimeters.Length != 2L * cols * rows ||
            width <= 0 || height <= 0 || !double.IsFinite(width) || !double.IsFinite(height)) return null;
        return new(width, height, cols, rows, decimeters);
    }

    private short Sample(int col, int row) =>
        BinaryPrimitives.ReadInt16LittleEndian(_decimeters.AsSpan(2 * (row * _cols + col)));

    // Sample the actual departure corridor, including its endpoints, at most 5 m apart.
    internal double? Peak(WorldPoint a, WorldPoint b)
    {
        double distance = a.DistanceTo(b);
        if (!double.IsFinite(distance) || distance > 4096) return null;
        int steps = Math.Max(1, (int)Math.Ceiling(distance / _step));
        double peak = double.NegativeInfinity;
        for (int i = 0; i <= steps; i++)
        {
            double t = (double)i / steps;
            if (Elevation(new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t)) is not double z) return null;
            peak = Math.Max(peak, z);
        }
        return peak;
    }

    public double? Elevation(WorldPoint position)
    {
        if (!(position.X >= 0 && position.X <= _width && position.Y >= 0 && position.Y <= _height)) return null;
        return _surface?.Invoke(position) ?? Fallback(position);
    }

    internal double? Fallback(WorldPoint position)
    {
        var (x, y) = position;
        if (!(x >= 0 && x <= _width && y >= 0 && y <= _height)) return null;

        // Match relief.ts: north-up, with the last samples on the east and south edges.
        double u = x / _width * (_cols - 1), v = y / _height * (_rows - 1);
        int i = Math.Min(_cols - 2, (int)u), j = Math.Min(_rows - 2, (int)v);
        double Row(int n) => Sample(i, n) * (1 - (u - i)) + Sample(i + 1, n) * (u - i);
        double dm = Row(j) * (1 - (v - j)) + Row(j + 1) * (v - j);
        // JavaScript Math.round resolves half steps toward positive infinity.
        return Math.Floor(dm + 0.5) / 10;
    }
}
