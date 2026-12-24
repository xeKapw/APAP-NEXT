using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Apap.Games.AzurPromilia;

namespace Apap.Desktop;

internal static class StorageFiles
{
    internal sealed record Item(string Path, long Bytes, DateTime CreatedUtc, DateTime WrittenUtc, string Hash);

    // Only published, host-named cache entries. Never recurse or infer ownership from an extension.
    internal static bool ToolCacheFile(string name) => Regex.IsMatch(name, @"\Aapap-[0-9a-f]{32}\.cache\z");

    internal static HashSet<Item> Preview(string root, string scope, DateTimeOffset cutoff, string currentSession,
        CancellationToken cancel, HashSet<string>? evidence = null)
    {
        var files = new HashSet<Item>();
        Visit(root, scope, cutoff, currentSession, cancel, item => files.Add(item), evidence: evidence);
        return files;
    }

    internal static (int Count, long Bytes) Remove(string root, string scope, DateTimeOffset cutoff, string currentSession,
        HashSet<Item> expected, CancellationToken cancel)
    {
        int count = 0;
        long bytes = 0;
        // Re-enumerate from the shared root. A preview never supplies a path to delete.
        Visit(root, scope, cutoff, currentSession, cancel, item =>
        {
            if (!expected.Contains(item)) return;
            File.Delete(item.Path);
            count++;
            bytes += item.Bytes;
        }, expected.ToDictionary(x => x.Path, StringComparer.Ordinal), expected.Select(x => x.Path).ToHashSet(StringComparer.OrdinalIgnoreCase));
        return (count, bytes);
    }

    private static void Visit(string root, string scope, DateTimeOffset cutoff, string currentSession,
        CancellationToken cancel, Action<Item> visit, Dictionary<string, Item>? expected = null, HashSet<string>? evidence = null)
    {
        cancel.ThrowIfCancellationRequested();
        if (!LogRetention.ValidSession(currentSession)) return;
        string[] folders = scope switch
        {
            "logs" => ["records/logs", "diagnostics"],
            "exports" => ["records/exports"],
            "shots" => ["screenshots"],
            "eggImages" => ["eggs"],
            "eggJaImages" => ["ja-JP/eggs"],
            "toolCache" => ["cache"],
            "cache" => AtlasDownload.TileFolders.ToArray(),
            _ => []
        };
        foreach (string folder in folders)
        {
            try
            {
                var directory = new DirectoryInfo(Path.Combine(root, folder));
                if (!Regular(directory)) continue;
                var entries = scope == "cache" ? AtlasDownload.CompletedTiles(root, directory, cutoff.UtcDateTime, cancel)
                    : directory.EnumerateFiles().Where(f => scope is "eggImages" or "eggJaImages"
                        ? evidence?.Contains(f.FullName) == true : scope == "toolCache" ? ToolCacheFile(f.Name)
                        : Allowed(folder, f.Name, f.LastWriteTimeUtc, currentSession));
                foreach (var file in entries)
                {
                    cancel.ThrowIfCancellationRequested();
                    try
                    {
                        if (file.LastWriteTimeUtc >= cutoff.UtcDateTime || !Regular(file)) continue;

                        // Deny readers and writers through confirmation; allow deletion while the stream is still open.
                        using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Delete);
                        var handle = stream.SafeFileHandle;
                        var written = File.GetLastWriteTimeUtc(handle);
                        if (written >= cutoff.UtcDateTime || written != file.LastWriteTimeUtc) continue;
                        var created = File.GetCreationTimeUtc(handle);
                        long bytes = stream.Length;
                        if (expected != null && (!expected.TryGetValue(file.FullName, out var previous) ||
                            previous.Bytes != bytes || previous.CreatedUtc != created || previous.WrittenUtc != written)) continue;
                        var hash = SHA256.HashDataAsync(stream, cancel).AsTask().GetAwaiter().GetResult();
                        cancel.ThrowIfCancellationRequested();
                        if (Regular(file) && file.Length == bytes && file.LastWriteTimeUtc == written && file.CreationTimeUtc == created)
                            visit(new(file.FullName, bytes, created, written, Convert.ToHexString(hash)));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
        }
    }

    internal static bool Regular(FileSystemInfo entry)
    {
        entry.Refresh();
        if (!entry.Exists || (entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System |
            FileAttributes.Hidden | FileAttributes.ReadOnly | FileAttributes.Offline)) != 0) return false;
        for (var parent = entry is FileInfo file ? file.Directory : ((DirectoryInfo)entry).Parent;
             parent != null; parent = parent.Parent)
            if (File.GetAttributes(parent.FullName).HasFlag(FileAttributes.ReparsePoint)) return false;
        return true;
    }

    private static bool Allowed(string folder, string name, DateTime writtenUtc, string currentSession)
    {
        switch (folder)
        {
            case "records/logs": return Previous("run-");
            case "diagnostics": return Previous("events-");
            case "records/exports": return name.EndsWith(".zip", StringComparison.Ordinal) && Previous("F11-");
            case "screenshots":
                return Regex.IsMatch(name, @"\AAPAP_[0-9]{8}_[0-9]{6}_[0-9]{3}_[1-9][0-9]{0,4}x[1-9][0-9]{0,4}\.png\z") &&
                    DateTime.TryParseExact(name.AsSpan(5, 19), "yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
            default: return false;
        }

        bool Previous(string prefix) => LogRetention.Identify(prefix, name, writtenUtc, includeMarker: true) is { } session &&
            !session.Id.Equals(currentSession, StringComparison.OrdinalIgnoreCase);
    }
}
