using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Apap.Windows;

public sealed record SessionEnvironmentItem(string Key, bool Ok, string? Detail = null,
    bool Experimental = false, string? Reason = null);
public sealed record SessionEnvironmentReport(bool CanRepair, bool CanRestore,
    IReadOnlyList<SessionEnvironmentItem> Items, string? Error = null, string? Warning = null)
{
    public bool Ready => Error == null && Items.All(i => i.Ok);
}

public static class SessionEnvironment
{
    const string Policy = @"SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services";
    const string Terminal = @"SYSTEM\CurrentControlSet\Control\Terminal Server";
    const string Gpu = "bEnumerateHWBeforeSW";
    const string Backup = @"SOFTWARE\APAP NEXT\SessionEnvironment";
    const string BackupConflict = "session.backupConflict";
    const string StartupBackup = @"SOFTWARE\APAP\StartupGuard";
    const string Term = "TermService", Schedule = "Schedule";

    public static SessionEnvironmentReport Check(string root, bool connected = false)
    {
        string? error = null;
        bool Read(Func<bool> probe)
        {
            try { return probe(); }
            catch (Exception ex)
            {
                Trace.TraceError("Session environment: {0}", ex);
                error = "session.checkFailed";
                return false;
            }
        }

        SessionEnvironmentItem system = new("system", false, Reason: "session.system.unknown");
        Read(() => (system = CheckSystem()).Ok);
        bool admin = Read(() =>
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        });
        bool child = Read(ChildEnabled);
        bool term = Read(() => Running(Term)), schedule = Read(() => Running(Schedule));
        bool gpu = Read(() => Value(Policy, Gpu) is 1);
        bool host = Read(ValidHost), runtime = Read(DesktopRuntime);
        bool location = !host || Read(() => SessionLocation.Allowed(AppContext.BaseDirectory));
        // The connected host can legitimately hold the startup lease for three minutes.
        bool startup = connected || Read(StartupRestored);
        List<SessionEnvironmentItem> items = [system, new("admin", admin, Reason: "session.adminRequired"), new("child", child), new("term", term),
            new("schedule", schedule), new("gpu", gpu), new("host", host), new("runtime", runtime)];
        if (host) items.Add(new("location", location, Reason: location ? null :
            error == null ? "session.locationLow" : "session.locationUnknown"));
        if (!connected) items.Add(new("startup", startup, Reason: startup ? null : "session.startupPending"));
        SessionEnvironmentItem? slot = null;
        if (!connected && admin && term && system.Ok)
            Read(() => (slot = SessionExit.SlotProblem()) == null);
        if (slot != null) items.Add(slot);
        string? warning = null;
        bool restore = Read(() =>
        {
            using var saved = Registry.LocalMachine.OpenSubKey(Backup);
            if (saved == null || saved.ValueCount <= 1) return false;
            if (Owns(saved, root)) return true;
            warning = BackupConflict;
            return false;
        });
        bool fix = system.Ok && !(child && term && schedule && gpu && startup);
        if (fix && !term && !Read(LocalOnly)) error ??= "session.remotePolicy";
        bool canChange = location && admin && slot == null && warning == null && (startup || (host && runtime));
        return new(canChange && fix && error == null,
            canChange && (restore || (!startup && error == null)), items, error, warning);
    }

    static bool StartupRestored()
    {
        using var pending = Registry.LocalMachine.OpenSubKey(StartupBackup);
        return pending == null;
    }

    static bool Owns(RegistryKey saved, string root) => string.Equals(saved.GetValue("Root") as string,
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), StringComparison.OrdinalIgnoreCase);

    static object? Value(string path, string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey(path);
        return key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
    }

    internal static SessionEnvironmentItem CheckSystem()
    {
        const string current = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        var version = Environment.OSVersion.Version;
        var arch = RuntimeInformation.OSArchitecture;
        var edition = Value(current, "EditionID") as string;
        var release = Value(current, "DisplayVersion") as string;
        int? remote = SLGetWindowsInformationDWORD("TerminalServices-RemoteConnectionManager-AllowRemoteConnections",
            out uint allowed) == 0 ? (int)allowed : null;
        var result = SessionCompatibility.Evaluate(version, arch, edition, Value(Policy, "fDenyTSConnections"), remote);
        string name = edition?.StartsWith("Server", StringComparison.OrdinalIgnoreCase) == true
            ? "Windows Server" : $"Windows {(version.Build >= 22000 ? 11 : version.Major)}";
        string detail = string.Join(" · ", new[] { name, edition, release, version.Build.ToString(), arch.ToString() }
            .Where(part => !string.IsNullOrWhiteSpace(part)));
        return new("system", result.Ok, detail, result.Experimental, result.Reason);
    }

    static bool LocalOnly() => Value(Policy, "fDenyTSConnections") == null && Value(Terminal, "fDenyTSConnections") is 1;

    static bool ChildEnabled()
    {
        Require(WTSIsChildSessionsEnabled(out bool enabled));
        return enabled;
    }

    static bool ValidHost()
    {
        try
        {
            using var verified = new ChildHost.VerifiedHost();
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (InvalidDataException) { return false; }
    }

    static bool DesktopRuntime() => Environment.Version.Major == 10 && Environment.Is64BitProcess &&
        new[] { "hostfxr.dll", "hostpolicy.dll", "coreclr.dll", "System.Windows.Forms.dll",
            "System.Windows.Forms.Primitives.dll", "System.ServiceProcess.ServiceController.dll" }
            .All(file => File.Exists(Path.Combine(AppContext.BaseDirectory, file)));

    public static SessionEnvironmentReport Repair(string root) => Change(root, false);
    public static SessionEnvironmentReport Restore(string root) => Change(root, true);

    static SessionEnvironmentReport Change(string root, bool restore)
    {
        var before = Check(root);
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                return before with { Error = "session.adminRequired" };
            if (restore ? !before.CanRestore : !before.CanRepair) return before;
            // With child sessions disabled Windows can return ERROR_NOT_FOUND and the empty sentinel.
            if (SessionExit.SlotProblem() is { } problem)
                return before with { CanRepair = false, CanRestore = false, Items = [.. before.Items, problem] };

            // Only the verified host understands lease ownership and the original per-user backups.
            if (!StartupRestored())
            {
                ChildHost.RestoreStartup();
                if (!StartupRestored()) return before with { Error = "session.startupPending" };
                if (restore && Check(root) is { CanRestore: false } restored) return restored;
            }

            // Keep the undo journal under administrator control, outside the importable profile.
            using var saved = Registry.LocalMachine.CreateSubKey(Backup);
            if (!restore && saved.ValueCount <= 1)
                saved.SetValue("Root", Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)));
            if (!Owns(saved, root)) return before with { CanRepair = false, CanRestore = false, Warning = BackupConflict };
            if (restore)
            {
                if (saved.GetValue("Child") is 0)
                {
                    if (ChildEnabled()) Require(WTSEnableChildSessions(false));
                    if (ChildEnabled()) throw new InvalidOperationException();
                    saved.DeleteValue("Child");
                }
                if (saved.GetValue(Gpu) is int old)
                {
                    using var policy = Registry.LocalMachine.CreateSubKey(Policy);
                    object? current = policy.GetValue(Gpu);
                    if (current is 1)
                    {
                        if (old == -1) policy.DeleteValue(Gpu);
                        else policy.SetValue(Gpu, old);
                    }
                    else if (!Equals(current, old == -1 ? null : (object)old)) throw new InvalidOperationException();
                    saved.DeleteValue(Gpu);
                }
                UpdateService(saved, Term, true);
                UpdateService(saved, Schedule, true);
                if (saved.ValueCount == 1) saved.DeleteValue("Root");
            }
            else
            {
                UpdateService(saved, Schedule, false);
                UpdateService(saved, Term, false);
                using var policy = Registry.LocalMachine.CreateSubKey(Policy);
                var gpu = policy.GetValue(Gpu);
                if (gpu is not 1)
                {
                    if (gpu is not (null or 0)) throw new InvalidDataException();
                    Apply(saved, Gpu, gpu == null ? -1 : 0, () => policy.SetValue(Gpu, 1));
                }
                if (!ChildEnabled())
                {
                    Apply(saved, "Child", 0, () => Require(WTSEnableChildSessions(true)));
                }
            }
            var after = Check(root);
            if (restore ? !after.CanRestore : after.Items.Where(i => i.Key is "child" or "term" or "schedule" or "gpu" or "startup").All(i => i.Ok)) return after;
        }
        catch (Exception ex) { Trace.TraceError("Session environment restore={0}: {1}", restore, ex); }
        return Check(root) with { Error = restore ? "session.restoreFailed" : "session.repairFailed" };
    }

    static void Apply(RegistryKey saved, string name, int original, Action write)
    {
        bool first = saved.GetValue(name) == null;
        if (first)
        {
            saved.SetValue(name, original);
            saved.Flush();
        }
        try { write(); }
        catch
        {
            if (first) saved.DeleteValue(name);
            throw;
        }
    }

    const int Query = 4, Start = 16, Stop = 32, Configure = 2;
    const int Stopped = 1, Active = 4, Disabled = 4, Manual = 3, Automatic = 2;

    static bool Running(string name)
    {
        using var service = Open(name, Query);
        return State(service) == Active;
    }

    static void UpdateService(RegistryKey saved, string name, bool restore)
    {
        string modeKey = name + "Start";
        if (restore && saved.GetValue(name) == null && saved.GetValue(modeKey) == null) return;
        using var service = Open(name, Query);
        int state = State(service);
        if (!restore && state == Active) return;
        if (state is not (Stopped or Active)) throw new InvalidOperationException();
        int mode = (int)Value(@"SYSTEM\CurrentControlSet\Services\" + name, "Start")!;
        int target = name == Term ? Manual : Automatic;
        if (restore)
        {
            if (name == Term && state == Active && Value(Policy, "fDenyTSConnections") is not 1 && !LocalOnly())
                throw new InvalidOperationException();
            if (saved.GetValue(name) is Stopped)
            {
                if (state == Active)
                {
                    using var control = Open(name, Stop);
                    Require(ControlService(control, 1, out _)); // Never cascade to dependent services.
                    Wait(service, Stopped);
                }
                saved.DeleteValue(name);
            }
            if (saved.GetValue(modeKey) is Disabled)
            {
                if (mode == target) ConfigureStart(name, Disabled);
                else if (mode != Disabled) throw new InvalidOperationException();
                saved.DeleteValue(modeKey);
            }
            return;
        }
        if (name == Term && !LocalOnly()) throw new InvalidOperationException();
        if (mode == Disabled)
        {
            Apply(saved, modeKey, Disabled, () => ConfigureStart(name, target));
        }
        using var start = Open(name, Start);
        Apply(saved, name, Stopped, () => Require(StartServiceW(start, 0, 0)));
        Wait(service, Active);
    }

    internal static void RestoreViewer()
    {
        using var service = Open("GameViewerService", Query | Start);
        if (State(service) == Stopped) Require(StartServiceW(service, 0, 0));
        Wait(service, Active);
    }

    static void ConfigureStart(string name, int mode)
    {
        using var service = Open(name, Configure);
        Require(ChangeServiceConfigW(service, -1, mode, -1, 0, 0, 0, 0, 0, 0, 0));
    }

    static void Wait(ScHandle service, int target)
    {
        var elapsed = Stopwatch.StartNew();
        while (State(service) != target)
        {
            if (elapsed.ElapsedMilliseconds >= 10000) throw new TimeoutException();
            Thread.Sleep(100);
        }
    }

    static ScHandle Open(string name, int access)
    {
        using var scm = OpenSCManagerW(0, 0, 1);
        Require(!scm.IsInvalid);
        var service = OpenServiceW(scm, name, access);
        Require(!service.IsInvalid);
        return service;
    }

    static int State(ScHandle service)
    {
        Require(QueryServiceStatus(service, out var status));
        return status.State;
    }

    static void Require(bool success)
    {
        if (!success) throw new Win32Exception();
    }

    sealed class ScHandle() : SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        protected override bool ReleaseHandle() => CloseServiceHandle(handle);
    }

    [StructLayout(LayoutKind.Sequential, Size = 28)]
    struct Status { public int Type, State; }

    [DllImport("slc.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SLGetWindowsInformationDWORD(string name, out uint value);
    [DllImport("wtsapi32.dll", SetLastError = true)]
    static extern bool WTSIsChildSessionsEnabled(out bool enabled);
    [DllImport("wtsapi32.dll", SetLastError = true)]
    static extern bool WTSEnableChildSessions(bool enabled);
    [DllImport("wtsapi32.dll", SetLastError = true)]
    internal static extern bool WTSGetChildSessionId(out uint id);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern ScHandle OpenSCManagerW(nint machine, nint database, int access);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern ScHandle OpenServiceW(ScHandle scm, string name, int access);
    [DllImport("advapi32.dll")]
    static extern bool CloseServiceHandle(nint handle);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool QueryServiceStatus(ScHandle service, out Status status);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool StartServiceW(ScHandle service, int count, nint args);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool ControlService(ScHandle service, int control, out Status status);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool ChangeServiceConfigW(ScHandle service, int type, int start, int error, nint binary,
        nint group, nint tag, nint dependencies, nint account, nint password, nint display);
}
