using System.IO.Compression;
using System.Runtime.InteropServices;
using Apap.Core;

namespace Apap.Games.AzurPromilia;

public sealed partial class NavMeshPack
{
    // Only derived cells and 2D wall segments. Never copy APNV payload sections.
    internal void WriteGrid(string file, float[] flight)
    {
        if (SourceHash.Length != 32 || Layers == null || !HasGraphOverlay) throw new InvalidDataException();
        using var output = File.Create(file);
        using var zip = new ZLibStream(output, CompressionLevel.Optimal);
        using var w = new BinaryWriter(zip);
        w.Write("APGRID2"u8);
        w.Write(SceneId);
        w.Write(SourceHash);
        w.Write(GridWidth);
        foreach (float v in new[] { CellMeters, XMin, ZMin, GroundMin, GroundStep, ObsMin, ObsStep }) w.Write(v);
        w.Write(TreeCount);
        w.Write(MemoryMarshal.AsBytes(_groundQ16.AsSpan()));
        w.Write(MemoryMarshal.AsBytes(_obsQ16.AsSpan()));
        w.Write(_flags);
        w.Write(MemoryMarshal.AsBytes(_penalty.AsSpan()));
        if (flight.Length != GridWidth * GridWidth) throw new InvalidDataException();
        w.Write(MemoryMarshal.AsBytes(flight.AsSpan()));
        w.Write(_treeTops.Count);
        foreach (var (cell, high) in _treeTops) { w.Write(cell); w.Write(high); }
        w.Write(_gates.Count);
        foreach (var (a, b) in _gates) { w.Write(a.X); w.Write(a.Y); w.Write(b.X); w.Write(b.Y); }
    }

    internal static NavMeshPack? Bundled(string folder, string id)
    {
        if (SceneIdFor(id) is not { } sid || !TryGetTransform(id, out var scale, out var ox, out var oz)) return null;
        string path = Path.Combine(folder, $"nav_{sid}.apgrid");
        if (!File.Exists(path)) return null;
        using var input = File.OpenRead(path);
        using var zip = new ZLibStream(input, CompressionMode.Decompress);
        using var r = new BinaryReader(zip);
        if (!r.ReadBytes(7).AsSpan().SequenceEqual("APGRID2"u8) || r.ReadInt32() != sid) throw new InvalidDataException();
        var digest = r.ReadBytes(32);
        int n = r.ReadInt32();
        if (n is < 1 or > 4096) throw new InvalidDataException();
        float cell = r.ReadSingle(), x = r.ReadSingle(), z = r.ReadSingle();
        float g = r.ReadSingle(), gs = r.ReadSingle(), o = r.ReadSingle(), os = r.ReadSingle();
        int trees = r.ReadInt32(), size = n * n;
        var ground = new ushort[size];
        var obstacle = new ushort[size];
        var flags = new byte[size];
        var penalty = new float[size];
        zip.ReadExactly(MemoryMarshal.AsBytes(ground.AsSpan()));
        zip.ReadExactly(MemoryMarshal.AsBytes(obstacle.AsSpan()));
        zip.ReadExactly(flags);
        zip.ReadExactly(MemoryMarshal.AsBytes(penalty.AsSpan()));
        var mesh = new NavMeshPack(id, sid, n, cell, x, z, scale, ox, oz, g, gs, o, os, [],
            ground, obstacle, trees, flags, ComputeWallDistance(flags, n), penalty)
            { SourceHash = digest, HasGraphOverlay = true };
        mesh._flightTops = new float[size];
        zip.ReadExactly(MemoryMarshal.AsBytes(mesh._flightTops.AsSpan()));
        int count = r.ReadInt32();
        if ((uint)count > size) throw new InvalidDataException();
        for (int i = 0; i < count; i++) mesh._treeTops[r.ReadInt32()] = r.ReadSingle();
        count = r.ReadInt32();
        if ((uint)count > 100000) throw new InvalidDataException();
        for (int i = 0; i < count; i++)
            mesh._gates.Add((new(r.ReadDouble(), r.ReadDouble()), new(r.ReadDouble(), r.ReadDouble())));
        if (zip.ReadByte() != -1 || input.Position != input.Length) throw new InvalidDataException();
        mesh.Layers = LayerGrid.OpenVerified(Path.ChangeExtension(path, ".aplayers"), sid, digest);
        mesh.ReadRoads(File.ReadAllBytes(Path.Combine(folder, $"road_2d_lines_{sid}.json")));
        return mesh;
    }
}
