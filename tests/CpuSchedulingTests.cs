using System.Buffers.Binary;
using Apap.Core;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void CpuScheduling()
    {
        var records = new byte[96];
        BinaryPrimitives.WriteUInt32LittleEndian(records.AsSpan(4), 48);
        BinaryPrimitives.WriteUInt16LittleEndian(records.AsSpan(30), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(records.AsSpan(32), 6);
        BinaryPrimitives.WriteUInt32LittleEndian(records.AsSpan(52), 48);
        BinaryPrimitives.WriteUInt16LittleEndian(records.AsSpan(78), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(records.AsSpan(80), 9);
        Check(ProcessTuning.CpuZeroCore(records) == 9, "CPU zero and SMT sibling are in the same physical core");
        Check(ProcessTuning.CpuZeroCore(records.AsSpan(0, 92)) == 0, "truncated topology is rejected");
        records[88] = 1;
        Check(ProcessTuning.CpuZeroCore(records) == 0, "alien processor group is rejected");
        Check(ProcessTuning.WithoutCore(0xFF, 9) == 0xF6, "all first-core threads excluded without adding bits");
        Check(ProcessTuning.WithoutCore(9, 9) == 0 && ProcessTuning.WithoutCore(4, 4) == 0,
            "empty or invalid mask is not applied");
        Check(ProcessTuning.WithoutCore(0x8000000000000001, 1) == 0x8000000000000000,
            "supports logical processor 63 on a single group");
        Check(ProcessTuning.Priority("idle") == 0x40 && ProcessTuning.Priority("belowNormal") == 0x4000 &&
            ProcessTuning.Priority("normal") == 0x20 && ProcessTuning.Priority("aboveNormal") == 0x8000 &&
            ProcessTuning.Priority("high") == 0x80, "only supported priority levels map to Windows classes");
        Check(ProcessTuning.Priority("original") == 0 && ProcessTuning.Priority("realtime") == 0 &&
            ProcessTuning.Priority(null) == 0, "default and invalid settings do not set priority");
        var lease = new ProcessOverride(0x20, 0x80);
        Check(lease.ShouldRestore(0x80) && !lease.ShouldRestore(0x40) && lease.Baseline(0x80) == 0x20 &&
            lease.Baseline(0x40) == 0x40, "restore only owned value and preserve external edits");
        Check(!new ProcessOverride(0x20, 0x20).ShouldRestore(0x20), "no-op does not require restoration");
    }
}