using System.Buffers.Binary;
using System.IO.Compression;
using Apap.Core;

namespace Apap.Games.AzurPromilia;

public sealed partial class NavMeshPack
{
    private static byte[] DecompressZlib(ReadOnlySpan<byte> compressed, int expectedSize)
    {
        try
        {
            using var input = new MemoryStream(compressed.ToArray(), writable: false);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = expectedSize > 0 ? new MemoryStream(expectedSize) : new MemoryStream();
            zlib.CopyTo(output);
            return output.ToArray();
        }
        catch (InvalidDataException ex)
        {
            throw new DataError("nav.meshInvalid", ex);
        }
    }

    private static ushort ReadU16(ReadOnlySpan<byte> s, ref int o)
    {
        ushort v = BinaryPrimitives.ReadUInt16LittleEndian(s.Slice(o, 2));
        o += 2;
        return v;
    }

    private static uint ReadU32(ReadOnlySpan<byte> s, ref int o)
    {
        uint v = BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(o, 4));
        o += 4;
        return v;
    }

    private static float ReadF32(ReadOnlySpan<byte> s, ref int o)
    {
        float v = BinaryPrimitives.ReadSingleLittleEndian(s.Slice(o, 4));
        o += 4;
        return v;
    }

    private static ushort[] ReadU16Array(ReadOnlySpan<byte> s, ref int o, int count)
    {
        var arr = new ushort[count];
        for (int i = 0; i < count; i++)
        {
            arr[i] = BinaryPrimitives.ReadUInt16LittleEndian(s.Slice(o, 2));
            o += 2;
        }
        return arr;
    }
}
