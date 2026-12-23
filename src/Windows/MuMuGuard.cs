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

    internal static async Task<T> DuringConnectAsync<T>(Func<Task<T>> connect, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Installed(MuMu) && !Installed(Viewer)) return await connect().ConfigureAwait(false);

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
                try {
                    $services = [System.ServiceProcess.ServiceController]::GetServices()
                    foreach ($key in '{{MuMu}}','{{Viewer}}') {
                        $s = $services | Where-Object { $_.ServiceName -eq $key }
                        if (!$s) { continue }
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
                    [Console]::WriteLine('ready:' + ($restore.ServiceName -join ','))
                    while (!$release.WaitOne(250) -and !$parent.HasExited) {
                        # Allow the bounded native connect (150s) and full cleanup (50s).
                        if ($clock.Elapsed.TotalSeconds -gt 210) { throw 'guard timeout' }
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
            var ready = await guard.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20), token)
                .ConfigureAwait(false);
            if (ready?.StartsWith("ready:", StringComparison.Ordinal) != true)
                throw new IOException("session.guardStart");
            Trace.TraceInformation("Child session service guard {0}", ready);
            token.ThrowIfCancellationRequested();
            return await connect().ConfigureAwait(false);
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
