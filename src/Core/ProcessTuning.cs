using System.Buffers.Binary;

namespace Apap.Core;

public static class ProcessTuning
{
    public static uint Priority(string? value) => value switch
    {
        "idle" => 0x40, "belowNormal" => 0x4000, "normal" => 0x20,
        "aboveNormal" => 0x8000, "high" => 0x80, _ => 0
    };

    public static ulong WithoutCore(ulong original, ulong excluded) =>
        (excluded & 1) == 0 ? 0 : original & ~excluded;

    // SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX / PROCESSOR_RELATIONSHIP on x64.
    public static ulong CpuZeroCore(ReadOnlySpan<byte> records)
    {
        while (records.Length >= 48)
        {
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(records[4..]);
            if (size < 48 || size > records.Length) break;
            uint kind = BinaryPrimitives.ReadUInt32LittleEndian(records);
            ushort groups = BinaryPrimitives.ReadUInt16LittleEndian(records[30..]);
            ulong mask = BinaryPrimitives.ReadUInt64LittleEndian(records[32..]);
            if (kind == 0 && groups == 1 && BinaryPrimitives.ReadUInt16LittleEndian(records[40..]) == 0 && (mask & 1) != 0)
                return mask;
            records = records[(int)size..];
        }
        return 0;
    }
}

public readonly record struct ProcessOverride(ulong Original, ulong Applied)
{
    public ulong Baseline(ulong current) => current == Applied ? Original : current;
    public bool ShouldRestore(ulong current) => current == Applied && Original != Applied;
}
