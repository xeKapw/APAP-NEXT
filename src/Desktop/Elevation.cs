using Apap.Games.AzurPromilia;
using Apap.Windows;
using System.ComponentModel;
using System.Diagnostics;

namespace Apap.Desktop;

internal static class Elevation
{
    internal static bool RelaunchIfNeeded(string root, bool explicitRoot)
    {
        // The updater must monitor the same process that acknowledges startup.
        if (UpdateInstaller.AwaitingStartup) return false;
        if (Environment.ProcessPath is not { } exe ||
            !string.Equals(Path.GetFileName(exe), "APAP-NEXT.exe", StringComparison.OrdinalIgnoreCase)) return false;
        string file = Workbench.ProfileFile(root, Workbench.JapaneseEnabled(root), "settings.json");
        Settings settings;
        try
        {
            settings = File.Exists(file) ? JsonFile.Read<Settings>(file).Normalize() : Settings.Defaults();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or DataError or JsonException)
        {
            // Let the workbench report an unreadable profile in its normal diagnostics.
            return false;
        }
        if (!settings.AutoElevate || !GameDevice.IsUnelevated) return false;
        return Launch(exe, explicitRoot ? root : null, false);
    }

    internal static bool Restart(string root) => GameDevice.IsUnelevated && !UpdateInstaller.AwaitingStartup &&
        Environment.ProcessPath is { } exe && Launch(exe, root, true);

    private static bool Launch(string exe, string? root, bool restart)
    {
        var launch = new ProcessStartInfo(exe)
        {
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = true,
            Verb = "runas"
        };
        if (restart)
        {
            launch.ArgumentList.Add("--wait-parent");
            launch.ArgumentList.Add(Environment.ProcessId.ToString());
        }
        if (root != null)
        {
            launch.ArgumentList.Add("--data");
            launch.ArgumentList.Add(root);
        }
        try
        {
            using var elevated = Process.Start(launch);
            return elevated != null;
        }
        catch (Win32Exception)
        {
            // Consent was declined or unavailable. Editing and history remain available.
            return false;
        }
    }
}
