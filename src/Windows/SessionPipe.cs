using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Apap.Windows;

// Pin the original process through pipe verification and exit confirmation. Process.SafeHandle
// requests full access, including write rights that neither side of the pipe needs.
public sealed class SessionPeer : IDisposable
{
    private readonly SafeProcessHandle _handle;
    public int Id { get; }
    internal uint SessionId { get; }

    public SessionPeer(int pid)
    {
        if (pid <= 0) throw new ArgumentOutOfRangeException(nameof(pid));
        Id = pid;
        _handle = GameDevice.OpenProcess(0x101000, false, (uint)pid); // SYNCHRONIZE | QUERY_LIMITED_INFORMATION
        try
        {
            if (_handle.IsInvalid || !GameDevice.ProcessIdToSessionId((uint)pid, out uint session)) throw new Win32Exception();
            SessionId = session;
        }
        catch { Dispose(); throw; }
    }

    internal bool SameExecutable()
    {
        var path = new StringBuilder(32768);
        int size = path.Capacity;
        return GameDevice.QueryFullProcessImageNameW(_handle, 0, path, ref size) &&
            string.Equals(path.ToString(), Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
    }

    public bool HasExited => WaitForSingleObject(_handle, 0) switch
    {
        0 => true, 258 => false, _ => throw new Win32Exception()
    };
    public int ExitCode => GameDevice.GetExitCodeProcess(_handle, out uint code) ? unchecked((int)code) : throw new Win32Exception();
    public async Task WaitForExitAsync(CancellationToken cancel)
    {
        while (!HasExited) await Task.Delay(100, cancel).ConfigureAwait(false);
    }
    public void Dispose() => _handle.Dispose();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);
}

public static class SessionPipe
{
    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);

    public static void Verify(SessionPeer peer, int childSession, PipeStream rpc, PipeStream emergency)
    {
        using var self = Process.GetCurrentProcess();
        bool VerifyPipe(PipeStream pipe)
        {
            uint id;
            bool ok = pipe is NamedPipeServerStream
                ? GetNamedPipeClientProcessId(pipe.SafePipeHandle, out id)
                : GetNamedPipeServerProcessId(pipe.SafePipeHandle, out id);
            return ok && id == peer.Id;
        }

        if (childSession <= 0 || self.SessionId == peer.SessionId ||
            (rpc is NamedPipeServerStream ? peer.SessionId : self.SessionId) != childSession ||
            !VerifyPipe(rpc) || !VerifyPipe(emergency) || !peer.SameExecutable() || peer.HasExited)
            throw new UnauthorizedAccessException();
    }
}
