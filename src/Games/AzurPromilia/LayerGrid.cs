using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using Apap.Core;

namespace Apap.Games.AzurPromilia;

// Coordinates are scene metres, east/north. Heights always use scene metres.
internal readonly record struct Cell(int X, int Z)
{
    internal static Cell Nearest(WorldPoint scene) =>
        new((int)Math.Floor(scene.X + .5), (int)Math.Floor(scene.Y + .5));
    public static readonly Cell[] Steps = [new(1, 0), new(0, 1), new(-1, 0), new(0, -1), new(1, 1), new(-1, 1), new(-1, -1), new(1, -1)];
    public static Cell operator +(Cell a, Cell b) => new(a.X + b.X, a.Z + b.Z);
    internal Cell Tile => new((int)Math.Floor(X / (double)TileSize), (int)Math.Floor(Z / (double)TileSize));
    public const int TileSize = 96;
    public double Distance(Cell b) => Math.Sqrt((double)(X - b.X) * (X - b.X) + (double)(Z - b.Z) * (Z - b.Z));
}
internal readonly record struct Layer(short Dm, byte Kind, uint Links)
{
    public int Target(int direction) => (int)((Links >> (direction * 4)) & 15) - 1;
    public double Height => Dm / 10d;
}
internal readonly record struct Node(Cell Point, int Level);


internal sealed class LayerGrid(Func<Cell, Layer[][]> load)
{
    private readonly ConcurrentDictionary<Cell, Lazy<Layer[][]>> tiles = new();
    private const int N = Cell.TileSize;
    internal const int Magic = 0x31475041;
    internal int Width, Height;
    internal double MetersPerPixel;
    internal bool Matches(AtlasInfo atlas) => Width == atlas.Width && Height == atlas.Height && MetersPerPixel == atlas.MetersPerPixel;

    // Only the compressed grid is installed. Decode tiles on demand from memory.
    internal static LayerGrid Open(string path, int sceneId, byte[] apnv, byte[]? apgr)
    {
        return OpenVerified(path, sceneId, SourceDigest(apnv, apgr));
    }

    internal static byte[] SourceDigest(byte[] apnv, byte[]? apgr)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(apnv);
        if (apgr != null) hash.AppendData(apgr);
        return hash.GetHashAndReset();
    }

    internal static LayerGrid OpenVerified(string path, int sceneId, byte[] digest)
    {
        var data = File.ReadAllBytes(path);
        if (data.Length < 100 || !SHA256.HashData(data.AsSpan(0, data.Length - 32)).AsSpan().SequenceEqual(data.AsSpan(data.Length - 32)))
            throw new InvalidDataException();
        using var r = new BinaryReader(new MemoryStream(data, 0, data.Length - 32, false));
        if (r.ReadInt32() != Magic || r.ReadInt32() != sceneId || !r.ReadBytes(32).SequenceEqual(digest))
            throw new InvalidDataException();
        var index = new Dictionary<Cell, (int Offset, int Size)>();
        var grid = new LayerGrid(key => index.TryGetValue(key, out var part)
            ? Decode(key, new MemoryStream(data, part.Offset, part.Size, false)) : Empty)
        { Width = r.ReadInt32(), Height = r.ReadInt32(), MetersPerPixel = r.ReadDouble() };
        int count = r.ReadInt32();
        if (count is < 1 or > 4096) throw new InvalidDataException();
        for (int i = 0; i < count; i++)
        {
            var key = new Cell(r.ReadInt32(), r.ReadInt32());
            int length = r.ReadInt32();
            if (length <= 0 || length > r.BaseStream.Length - r.BaseStream.Position ||
                !index.TryAdd(key, ((int)r.BaseStream.Position, length))) throw new InvalidDataException();
            r.BaseStream.Position += length;
        }
        if (r.BaseStream.Position != r.BaseStream.Length) throw new InvalidDataException();
        return grid;
    }
    private static readonly Layer[][] Empty = Enumerable.Repeat(Array.Empty<Layer>(), N * N).ToArray();
    // A map preview must not populate the navigation cache with every tile.
    internal Layer[][] ReadSurfaceTile(Cell key) => load(key);
    internal static short Surface(Layer[] layers)
    {
        short top = short.MinValue;
        foreach (var layer in layers)
            if (layer.Kind >= 3 && layer.Dm > top) top = layer.Dm;
        return top;
    }
    public Layer[] At(Cell p)
    {
        var tile = p.Tile;
        if (!tiles.TryGetValue(tile, out var entry))
            entry = tiles.GetOrAdd(tile, key => new Lazy<Layer[][]>(() => load(key)));
        return entry.Value[(p.Z - tile.Z * N) * N + p.X - tile.X * N];
    }
    internal int TileCount => tiles.Count;
    internal static Layer[][] Decode(Cell key, Stream stream)
    {
        using var r = new BinaryReader(new ZLibStream(stream, CompressionMode.Decompress));
        if (r.ReadInt32() != 0x314C5041 || r.ReadInt32() != key.X || r.ReadInt32() != key.Z)
            throw new InvalidDataException();
        var tile = new Layer[N * N][];
        for (int i = 0; i < tile.Length; i++)
        {
            int n = r.ReadByte();
            if (n > 15) throw new InvalidDataException();
            var layers = tile[i] = n == 0 ? [] : new Layer[n];
            for (int k = 0; k < n; k++) layers[k] = new(r.ReadInt16(), r.ReadByte(), r.ReadUInt32());
        }
        if (r.ReadInt32() != tile.Length) throw new InvalidDataException();
        return tile;
    }
    public bool Walkable(Node node)
    {
        var layers = At(node.Point);
        return (uint)node.Level < layers.Length && layers[node.Level].Kind >= 3;
    }

    // Layer numbers belong to individual cells. Only follow the baked neighbour index.
    public Node? Trace(Node start, Cell end, List<Node>? steps = null)
    {
        if (!Walkable(start)) return null;
        var p = start.Point;
        int level = start.Level, dx = end.X - p.X, dz = end.Z - p.Z;
        int n = Math.Max(Math.Abs(dx), Math.Abs(dz));
        steps?.Add(start);
        for (int i = 1; i <= n; i++)
        {
            var q = new Cell(start.Point.X + (int)Math.Round(dx * i / (double)n), start.Point.Z + (int)Math.Round(dz * i / (double)n));
            int k = 0;
            while (p + Cell.Steps[k] != q) k++;
            level = At(p)[level].Target(k);
            if (!Walkable(new(q, level))) return null;
            steps?.Add(new(q, level));
            p = q;
        }
        return new(p, level);
    }

    public Node[] Search(Node start, Cell goal, Func<Node, bool> accept, Func<Cell, Cell, bool> clear,
        CancellationToken token, out int visited, Func<Cell, bool>? road = null, int margin = 50)
    {
        token.ThrowIfCancellationRequested();
        visited = 0;
        if (!Walkable(start)) return [];
        var line = new List<Node>();
        if (clear(start.Point, goal) && Trace(start, goal, line) is { } end && accept(end)) return [.. line];
        var costs = new Dictionary<Node, double> { { start, 0 } };
        var came = new Dictionary<Node, Node>();
        var closed = new HashSet<Node>();
        var open = new PriorityQueue<Node, double>();
        open.Enqueue(start, 0);
        var left = Math.Min(start.Point.X, goal.X) - margin;
        var right = Math.Max(start.Point.X, goal.X) + margin;
        var bottom = Math.Min(start.Point.Z, goal.Z) - margin;
        var top = Math.Max(start.Point.Z, goal.Z) + margin;
        while (open.TryDequeue(out var n, out _))
        {
            if (!closed.Add(n)) continue;
            if ((closed.Count & 127) == 0) token.ThrowIfCancellationRequested();
            visited = closed.Count;
            if (accept(n))
            {
                List<Node> path = [];
                while (true)
                {
                    path.Add(n);
                    if (n == start) break;
                    var prev = came[n];
                    n = prev;
                }
                path.Reverse();
                return [.. path];
            }
            var a = At(n.Point)[n.Level];
            for (int i = 0; i < 8; i++)
            {
                int level = a.Target(i);
                if (level < 0) continue;
                var p = n.Point + Cell.Steps[i];
                if (p.X < left || p.X > right || p.Z < bottom || p.Z > top) continue;
                var next = new Node(p, level);
                if (closed.Contains(next) || !Walkable(next) || !clear(n.Point, p)) continue;
                var b = At(p)[level];
                double cost = costs[n] + (i < 4 ? 1 : Math.Sqrt(2)) * (b.Kind == 4 || road?.Invoke(p) == true ? .85 : 1) + Math.Abs(a.Height - b.Height) * .25;
                if (costs.TryGetValue(next, out var old) && cost >= old) continue;
                came[next] = n;
                costs[next] = cost;
                open.Enqueue(next, cost + p.Distance(goal) * .85);
            }
        }
        return [];
    }
}
