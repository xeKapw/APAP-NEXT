using System.Runtime.InteropServices;

namespace Apap.Desktop;

internal static class DesktopShortcut
{
    // Preserve click order even when the Shell folder is slow or redirected.
    private static readonly SemaphoreSlim Writes = new(1, 1);

    internal static async Task UpdateAsync(string desktop, string exe, string data, string icon, bool create)
    {
        await Writes.WaitAsync().ConfigureAwait(false);
        try
        {
            await Task.Run(() => Update(Path.Combine(desktop, "APAP NEXT.lnk"), exe, data, icon, create))
                .ConfigureAwait(false);
        }
        finally { Writes.Release(); }
    }

    private static void Update(string path, string exe, string data, string icon, bool create)
    {
        bool exists = File.Exists(path);
        if (!exists && !create) return;
        if (exists && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new DataError("appearance.conflict");

        var type = Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!;
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            dynamic link = shell.CreateShortcut(path);
            try
            {
                if (exists)
                {
                    // Only change this installation's icon. Preserve user arguments, hotkey and working directory.
                    if (!exe.Equals((string)link.TargetPath, StringComparison.OrdinalIgnoreCase))
                    {
                        if (create) throw new DataError("appearance.conflict");
                        return;
                    }
                    string location = link.IconLocation;
                    if (!create && (location.Equals(icon + ",0", StringComparison.OrdinalIgnoreCase) ||
                        location.Equals(icon + ", 0", StringComparison.OrdinalIgnoreCase))) return;
                }
                else
                {
                    link.TargetPath = exe;
                    link.WorkingDirectory = Path.GetDirectoryName(exe);
                    string standard = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "APAP-NEXT");
                    if (!standard.Equals(data, StringComparison.OrdinalIgnoreCase))
                    {
                        string root = Path.TrimEndingDirectorySeparator(data);
                        if (Path.EndsInDirectorySeparator(root)) root += Path.DirectorySeparatorChar;
                        link.Arguments = "--data \"" + root + "\"";
                    }
                }
                link.IconLocation = icon + ",0";
                link.Save();
            }
            finally { Marshal.FinalReleaseComObject(link); }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }
}
