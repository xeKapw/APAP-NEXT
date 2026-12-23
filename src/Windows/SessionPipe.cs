using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Apap.Windows;

public static class SessionPipe
{
    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);

    public static void Verify(Process peer, int childSession, PipeStream rpc, PipeStream emergency)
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

        // Pin the process handle for subsequent exit checks, even if its PID is recycled.
        _ = peer.SafeHandle;
        if (childSession <= 0 || self.SessionId == peer.SessionId ||
            (rpc is NamedPipeServerStream ? peer.SessionId : self.SessionId) != childSession ||
            !VerifyPipe(rpc) || !VerifyPipe(emergency) || peer.HasExited ||
            !string.Equals(peer.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException();
    }
}
