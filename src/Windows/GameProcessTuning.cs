using System.ComponentModel;
using System.Runtime.InteropServices;
using Apap.Core;
using Microsoft.Win32.SafeHandles;

namespace Apap.Windows;

// Independent of input, capture and workflow execution.
public sealed class GameProcessTuning : IDisposable
{
    private readonly Lock _gate = new();
    private readonly Timer _timer;
    private readonly RecentLog _log;
    private DeviceOptions _target = new();
    private SafeProcessHandle? _handle;
    private uint _pid, _priority;
    private bool _affinity, _retarget, _disposed;
    private ulong _firstCore;
    private ProcessOverride? _maskLease, _priorityLease;
    private string? _targetFault, _maskFault, _priorityFault;

    public GameProcessTuning(RecentLog log)
    {
        _log = log;
        _timer = new(_ => Tick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Configure(DeviceOptions target, bool affinity, string? priority)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _retarget |= target.WindowId != _target.WindowId || target.ProcessName != _target.ProcessName;
            _target = target;
            _affinity = affinity;
            _priority = ProcessTuning.Priority(priority);
            _timer.Change(0, Timeout.Infinite);
        }
    }

    private void Tick()
    {
        lock (_gate)
        {
            if (_disposed) return;
            try
            {
                Update();
                _targetFault = null;
            }
            catch (Win32Exception e) { Report(ref _targetFault, "settings.cpuTargetFault", e); }
            if (_affinity || _priority != 0 || _handle != null) _timer.Change(1200, Timeout.Infinite);
        }
    }

    private void Update()
    {
        if (_retarget || (!_affinity && _priority == 0))
        {
            Release();
            _retarget = false;
        }
        if (!_affinity && _priority == 0) return;
        if (_handle != null && WaitForSingleObject(_handle, 0) == 0) Release();

        nint window = WindowTarget.Find(_target);
        if (WindowTarget.TryMeasure(window, out var client) && (_handle == null || _pid != client.ProcessId))
        {
            var candidate = OpenProcess(0x100600, false, client.ProcessId); // SYNCHRONIZE | QUERY/SET_INFORMATION
            if (candidate.IsInvalid)
            {
                var error = LastError();
                candidate.Dispose();
                throw error;
            }
            if (!WindowTarget.IsOriginal(window, client.ProcessId) || window != WindowTarget.Find(_target) ||
                WaitForSingleObject(candidate, 0) != 258)
            {
                candidate.Dispose();
                return;
            }
            Release();
            _handle = candidate;
            _pid = client.ProcessId;
        }

        if (_handle == null) return;
        SyncMask(_affinity);
        SyncPriority(_priority);
    }

    private void SyncMask(bool enabled)
    {
        if (enabled == _maskLease.HasValue) return;
        try
        {
            ulong current = ReadMask();
            if (enabled)
            {
                _firstCore = _firstCore == 0 ? FirstCore() : _firstCore;
                ulong target = ProcessTuning.WithoutCore(current, _firstCore);
                if (target == 0) throw new Win32Exception(87);
                if (target != current && !SetProcessAffinityMask(_handle!, (nuint)target)) throw LastError();
                _maskLease = new(current, target);
                if (ReadMask() != target) throw new Win32Exception(13);
                _log.Add("settings.cpuAffinityApplied");
            }
            else if (_maskLease is { } lease)
            {
                if (lease.ShouldRestore(current))
                {
                    if (!SetProcessAffinityMask(_handle!, (nuint)lease.Original)) throw LastError();
                    if (ReadMask() != lease.Original) throw new Win32Exception(13);
                    _log.Add("settings.cpuAffinityRestored");
                }
                else if (current != lease.Applied) _log.Add("settings.cpuExternal");
                _maskLease = null;
            }
            _maskFault = null;
        }
        catch (Win32Exception e) { Report(ref _maskFault, "settings.cpuAffinityFault", e); }
    }

    private void SyncPriority(uint target)
    {
        if ((target == 0 && !_priorityLease.HasValue) || _priorityLease?.Applied == target) return;
        try
        {
            uint current = ReadPriority();
            if (target == 0 && _priorityLease is { } lease)
            {
                if (lease.ShouldRestore(current))
                {
                    if (!SetPriorityClass(_handle!, (uint)lease.Original)) throw LastError();
                    if (ReadPriority() != lease.Original) throw new Win32Exception(13);
                    _log.Add("settings.cpuPriorityRestored");
                }
                else if (current != lease.Applied) _log.Add("settings.cpuExternal");
                _priorityLease = null;
            }
            else
            {
                ulong original = _priorityLease?.Baseline(current) ?? current;
                if (current != target && !SetPriorityClass(_handle!, target)) throw LastError();
                _priorityLease = new(original, target);
                if (ReadPriority() != target) throw new Win32Exception(13);
                _log.Add("settings.cpuPriorityApplied");
            }
            _priorityFault = null;
        }
        catch (Win32Exception e) { Report(ref _priorityFault, "settings.cpuPriorityFault", e); }
    }

    private void Release()
    {
        if (_handle == null) return;
        if (WaitForSingleObject(_handle, 0) == 258)
        {
            SyncMask(false);
            SyncPriority(0);
        }
        _handle.Dispose();
        _handle = null;
        _pid = 0;
        _maskLease = _priorityLease = null;
        _maskFault = _priorityFault = null;
    }

    private void Report(ref string? previous, string key, Win32Exception error)
    {
        string code = error.NativeErrorCode.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (previous != code) _log.Add(key, code);
        previous = code;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _timer.Dispose();
            Release();
        }
    }

    private static ulong FirstCore()
    {
        if (!Environment.Is64BitProcess || GetActiveProcessorGroupCount() != 1) throw new Win32Exception(50);
        uint length = 0;
        GetLogicalProcessorInformationEx(0, null, ref length);
        if (length is < 48 or > 65536) throw new Win32Exception(13);
        byte[] bytes = new byte[length];
        if (!GetLogicalProcessorInformationEx(0, bytes, ref length)) throw LastError();
        return ProcessTuning.CpuZeroCore(bytes.AsSpan(0, (int)length)) is var mask && mask != 0
            ? mask : throw new Win32Exception(13);
    }

    private ulong ReadMask() =>
        GetProcessAffinityMask(_handle!, out nuint mask, out _) && mask != 0 ? mask : throw LastError();
    private uint ReadPriority() =>
        GetPriorityClass(_handle!) is var value && value != 0 ? value : throw LastError();
    private static Win32Exception LastError() => new(Marshal.GetLastWin32Error());

    [DllImport("kernel32", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);
    [DllImport("kernel32", SetLastError = true)]
    private static extern bool GetProcessAffinityMask(SafeProcessHandle process, out nuint processMask, out nuint systemMask);
    [DllImport("kernel32", SetLastError = true)]
    private static extern bool SetProcessAffinityMask(SafeProcessHandle process, nuint mask);
    [DllImport("kernel32", SetLastError = true)]
    private static extern uint GetPriorityClass(SafeProcessHandle process);
    [DllImport("kernel32", SetLastError = true)]
    private static extern bool SetPriorityClass(SafeProcessHandle process, uint priority);
    [DllImport("kernel32")]
    private static extern ushort GetActiveProcessorGroupCount();
    [DllImport("kernel32", SetLastError = true)]
    private static extern bool GetLogicalProcessorInformationEx(int relationship, [Out] byte[]? buffer, ref uint length);
}
