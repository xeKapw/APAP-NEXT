using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Apap.Core;

namespace Apap.Windows;

public sealed partial class GameDevice
{
    public static void CloseSessionClients(string game, string launcher)
    {
        lock (ClientLaunch)
        {
            VisitClients(game, launcher, close: true);
            VisitClients(game, launcher, verify: true);
        }
    }

    public static void StartLauncher(string game, string launcher, Action admitLaunch)
    {
        lock (ClientLaunch)
        {
            VisitClients(game, launcher);
            StartExecutable(ValidateClientPath(launcher).Path, admitLaunch);
        }
    }

    private static void VisitClients(string game, string launcher, bool close = false, bool verify = false)
    {
        var client = ValidateClientPath(game);
        var starter = ValidateClientPath(launcher);
        if (client.Path.Equals(starter.Path, StringComparison.OrdinalIgnoreCase)) throw new DataError("settings.sameExe");
        using var self = Process.GetCurrentProcess();
        foreach (var target in new[] { client, starter })
        {
            var matches = Process.GetProcessesByName(target.Launcher);
            var pending = new List<(int Id, SafeProcessHandle Handle)>();
            string stage = "query";
            int pid = 0;
            try
            {
                foreach (var process in matches)
                {
                    pid = process.Id;
                    stage = "session";
                    if (process.SessionId != self.SessionId) continue;
                    if (pid == self.Id) throw new DataError("settings.exe");
                    stage = "open";
                    var handle = OpenProcess(0x1000, false, (uint)pid); // QUERY_LIMITED_INFORMATION
                    if (handle.IsInvalid)
                    {
                        int error = Marshal.GetLastWin32Error();
                        handle.Dispose();
                        if (error == 87) continue; // Exited since enumeration.
                        throw new Win32Exception(error);
                    }
                    try
                    {
                        stage = "session";
                        if (!ProcessIdToSessionId((uint)pid, out uint session)) throw new Win32Exception();
                        if (session != self.SessionId) continue;
                        stage = "path";
                        var path = new StringBuilder(32768);
                        int size = path.Capacity;
                        if (!QueryFullProcessImageNameW(handle, 0, path, ref size)) throw new Win32Exception();
                        if (!target.Path.Equals(path.ToString(), StringComparison.OrdinalIgnoreCase) || Exited(handle)) continue;
                        if (verify) throw new TimeoutException();
                        if (!close) throw new DataError("device.clientRunning");
                        stage = "close";
                        process.CloseMainWindow();
                        pending.Add((pid, handle));
                        handle = null;
                    }
                    catch (Exception e) when (e is Win32Exception or InvalidOperationException && Exited(handle!)) { }
                    finally { handle?.Dispose(); }
                }
                // A launcher can have several helpers. Give the entire group one grace period.
                long deadline = Environment.TickCount64 + 5000;
                foreach (var item in pending)
                {
                    stage = "wait";
                    pid = item.Id;
                    while (!Exited(item.Handle) && Environment.TickCount64 < deadline) Thread.Sleep(100);
                    if (Exited(item.Handle)) continue;
                    stage = "terminate";
                    using var stop = OpenProcess(1, false, (uint)pid); // PROCESS_TERMINATE only after timeout
                    if (stop.IsInvalid || !CompareObjectHandles(item.Handle, stop) || !TerminateProcess(stop, 1))
                    {
                        int error = Marshal.GetLastWin32Error();
                        if (!Exited(item.Handle)) throw new Win32Exception(error);
                    }
                }
                stage = "verify";
                deadline = Environment.TickCount64 + 3000;
                foreach (var item in pending)
                {
                    pid = item.Id;
                    while (!Exited(item.Handle))
                    {
                        if (Environment.TickCount64 >= deadline) throw new TimeoutException();
                        Thread.Sleep(100);
                    }
                }
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException or TimeoutException)
            {
                var failure = new DataError("session.closeFailed", ex);
                failure.Data["client"] = $"{(target == client ? "game" : "launcher")} pid={pid} stage={(verify ? "rescan/" : "")}{stage} win32={(ex as Win32Exception)?.NativeErrorCode} {ex.GetType().Name}";
                throw failure;
            }
            finally
            {
                foreach (var item in pending) item.Handle.Dispose();
                foreach (var process in matches) process.Dispose();
            }
        }
    }

    private static bool Exited(SafeProcessHandle handle) => GetExitCodeProcess(handle, out uint code)
        ? code != 259 : throw new Win32Exception();

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool ProcessIdToSessionId(uint pid, out uint session);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    internal static extern bool QueryFullProcessImageNameW(SafeProcessHandle handle, uint flags, StringBuilder path, ref int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool GetExitCodeProcess(SafeProcessHandle handle, out uint code);
    [DllImport("kernelbase.dll", SetLastError = true)]
    private static extern bool CompareObjectHandles(SafeProcessHandle first, SafeProcessHandle second);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(SafeProcessHandle handle, uint code);
}
