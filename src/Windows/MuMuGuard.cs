using System.Diagnostics;
using Microsoft.Win32;

namespace Apap.Windows;

internal static class MuMuGuard
{
    const string MuMu = "MuMuRemoteService", Viewer = "GameViewerService";

    static bool Installed(string name)
    {
        using var service = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + name);
        return service != null;
    }

    internal static async Task<T> DuringConnectAsync<T>(Func<bool, Task<T>> connect, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var parent = Process.GetCurrentProcess();
        // The guard checks service availability; a registry probe cannot establish UU ownership.
        int viewerPid = ViewerConsole.ServerPid(parent.SessionId);
        if (viewerPid == 0 && !Installed(MuMu)) return await connect(false).ConfigureAwait(false);

        // The independent process owns both stop and restore. It watches the parent as well
        // as the normal release signal, with a final deadline in case the parent hangs.
        string name = @"Local\ApapConnect-" + Guid.NewGuid().ToString("N");
        using var release = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            WorkingDirectory = Environment.SystemDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "-NoProfile", "-NonInteractive", "-Command", $$"""
                $ErrorActionPreference = 'Stop'
                Add-Type -AssemblyName System.ServiceProcess
                $parent = [Diagnostics.Process]::GetProcessById({{Environment.ProcessId}})
                $release = [Threading.EventWaitHandle]::OpenExisting('{{name}}')
                $sc = [Environment]::SystemDirectory + '\sc.exe'
                $restore = @()
                $errors = @()
                function Test-ViewerOwner {
                    try {
                        Add-Type -Namespace Apap -Name ConsoleSession -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint WTSGetActiveConsoleSessionId();'
                        # The worker uses the workbench executable. Another instance is ambiguous.
                        $hosts = [Diagnostics.Process]::GetProcessesByName('apap_child_session_host')
                        if ($hosts.Length -ne 1 -or $hosts[0].SessionId -ne $parent.SessionId -or $hosts[0].HasExited -or
                            [Diagnostics.Process]::GetProcessesByName($parent.ProcessName).Length -ne 1) { return $false }
                        $servers = [Diagnostics.Process]::GetProcessesByName('GameViewerServer')
                        return $servers.Length -eq 1 -and $servers[0].Id -eq {{viewerPid}} -and
                            $servers[0].SessionId -eq $parent.SessionId -and !$servers[0].HasExited -and
                            [Apap.ConsoleSession]::WTSGetActiveConsoleSessionId() -eq $parent.SessionId
                    } catch { return $false }
                }
                try {
                    $services = [System.ServiceProcess.ServiceController]::GetServices()
                    foreach ($key in '{{MuMu}}','{{Viewer}}') {
                        $viewer = $key -eq '{{Viewer}}'
                        if ($viewer -and {{viewerPid}} -eq 0) { continue }
                        $s = $services | Where-Object { $_.ServiceName -eq $key }
                        if (!$s) { continue }
                        if ($viewer -and !(Test-ViewerOwner)) { continue }
                        $s.Refresh()
                        if ($s.Status -eq 'Stopped' -or $s.Status -eq 'Paused') { continue }
                        if ($s.Status -ne 'Running') { throw "$key $($s.Status)" }
                        if ($parent.HasExited -or $release.WaitOne(0)) { break }
                        # A direct SCM request fails rather than stopping dependent services.
                        & $sc stop $key | Out-Null
                        if ($LASTEXITCODE -ne 0) { throw "stop $key $LASTEXITCODE" }
                        $restore = @($s) + $restore
                        $s.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(6))
                    }
                    $clock = [Diagnostics.Stopwatch]::StartNew()
                    $limit = if ($restore.ServiceName -contains '{{Viewer}}') { 480 } else { 210 }
                    [Console]::WriteLine('ready:' + ($restore.ServiceName -join ','))
                    while (!$release.WaitOne(250) -and !$parent.HasExited) {
                        # Two bounded connections plus WTS, service and cleanup deadlines for UU.
                        if ($clock.Elapsed.TotalSeconds -gt $limit) { throw 'guard timeout' }
                    }
                } catch { $errors += $_.Exception.Message }
                finally {
                    foreach ($s in $restore) {
                        try {
                            $s.Refresh()
                            if ($s.Status -eq 'StopPending') {
                                $s.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(10))
                            }
                            if ($s.Status -eq 'Stopped') { $s.Start() }
                            $s.WaitForStatus('Running', [TimeSpan]::FromSeconds(10))
                        } catch { $errors += "restore $($s.ServiceName): $($_.Exception.Message)" }
                    }
                }
                if ($errors.Count) { [Console]::Error.WriteLine(($errors -join '; ')); exit 1 }
                """ }
        };
        using var guard = Process.Start(start) ?? throw new IOException("session.guardStart");
        var errors = guard.StandardError.ReadToEndAsync();
        try
        {
            var ready = await guard.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30), token)
                .ConfigureAwait(false);
            if (ready?.StartsWith("ready:", StringComparison.Ordinal) != true)
                throw new IOException("session.guardStart");
            Trace.TraceInformation("Child session service guard {0}", ready);
            token.ThrowIfCancellationRequested();
            bool restoreViewer = viewerPid > 0 && ready[6..].Split(',').Contains(Viewer, StringComparer.OrdinalIgnoreCase);
            if (restoreViewer) await ViewerConsole.WaitForExitAsync(parent.SessionId, token).ConfigureAwait(false);
            if (guard.HasExited) throw new IOException("session.guardFailed");
            return await connect(restoreViewer).ConfigureAwait(false);
        }
        finally
        {
            await RestoreAsync().ConfigureAwait(false);
        }

        // Restoration failure takes precedence over a cancelled or failed connection.
        async Task RestoreAsync()
        {
            try
            {
                release.Set();
                await guard.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(50)).ConfigureAwait(false);
                if (guard.ExitCode != 0) throw new IOException(await errors.ConfigureAwait(false));
                Trace.TraceInformation("Child session service guard released");
            }
            catch (Exception error)
            {
                Trace.TraceError("Child session service guard: {0}", error);
                throw new IOException("session.guardFailed", error);
            }
        }
    }
}
