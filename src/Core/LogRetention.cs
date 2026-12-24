using System.Globalization;

namespace Apap.Core;

public static class LogRetention
{
    private static readonly TimeSpan Beijing = TimeSpan.FromHours(8);
    private const string Stamp = "yyyyMMdd-HHmmss-fff";
    public static string NewSession(DateTimeOffset now) =>
        now.ToOffset(Beijing).ToString(Stamp, CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..8];

    public static bool ValidSession(string? id) => id is { Length: 28 } && id[19] == '-' &&
        id[20..].All(Uri.IsHexDigit) && Parse(id[..19], Stamp, out _);

    internal static bool SafeDirectory(string path)
    {
        var dir = new DirectoryInfo(path);
        for (int i = 0; i < 3 && dir != null; i++, dir = dir.Parent)
            if (dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        return true;
    }

    // Only application-named automatic exports. Always retain the just-written package.
    public static void TrimExports(string path, string session, string latest)
    {
        try
        {
            if (!ValidSession(session) || !SafeDirectory(path)) return;
            long size = 0;
            int count = 0;
            foreach (var file in new DirectoryInfo(path).EnumerateFiles($"F11-{session}-*.zip")
                .Where(f => !f.Attributes.HasFlag(FileAttributes.ReparsePoint) && Identify("F11-", f.Name, f.LastWriteTimeUtc)?.Id == session)
                .OrderByDescending(f => f.FullName.Equals(latest, StringComparison.OrdinalIgnoreCase)).ThenByDescending(f => f.LastWriteTimeUtc))
            {
                size += file.Length;
                if (++count > 3 || count > 1 && size > 256L * 1024 * 1024) file.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static void Clean(string home, DateTimeOffset now, string current)
    {
        var files = new List<(FileInfo File, string Id, DateTime Day)>();
        Collect(Path.Combine(home, "records", "logs"), "run-");
        Collect(Path.Combine(home, "records", "exports"), "F11-");
        Collect(Path.Combine(home, "diagnostics"), "events-");
        var keep = Retained(files.Select(x => (x.Id, x.Day)), now, current);
        foreach (var entry in files)
        {
            if (keep.Contains(entry.Id)) continue;
            try { entry.File.Delete(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        void Collect(string path, string prefix)
        {
            try
            {
                var dir = new DirectoryInfo(path);
                if (!dir.Exists) return;
                var root = new DirectoryInfo(home).FullName;
                for (var parent = dir; parent != null; parent = parent.Parent)
                {
                    if (parent.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
                    if (parent.FullName.Equals(root, StringComparison.OrdinalIgnoreCase)) break;
                }
                foreach (var file in dir.EnumerateFiles())
                {
                    if (file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    if (Identify(prefix, file.Name, file.LastWriteTimeUtc, includeMarker: true) is { } session)
                        files.Add((file, session.Id, session.Day));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public static (string Id, DateTime Day)? Identify(string prefix, string name, DateTimeOffset modified, bool includeMarker = false)
    {
        if (includeMarker && prefix == "run-" && name.Length == 47 && name.EndsWith(".log.incomplete", StringComparison.Ordinal))
            name = name[..^11];
        var written = modified.ToOffset(Beijing);
        if (prefix == "events-" && name.Length > 2 && name[^2] == '.' && name[^1] is '1' or '2' or '3')
            name = name[..^2];
        if (prefix == "events-" && name == "events.jsonl")
            return (written.ToString("yyyyMMdd", CultureInfo.InvariantCulture), written.Date);
        if (!name.StartsWith(prefix, StringComparison.Ordinal)) return null;
        string id = name[prefix.Length..];
        if (prefix == "F11-")
        {
            if (id.EndsWith(".tmp", StringComparison.Ordinal))
            {
                id = id[..^4];
                if (id.Length > 33 && id[^33] == '.' && Guid.TryParseExact(id[^32..], "N", out _)) id = id[..^33];
            }
            if (!id.EndsWith(".zip", StringComparison.Ordinal)) return null;
            id = id[..^4];
            if (id.Length < 48 || id[28] != '-' || !Parse(id[29..48], Stamp, out _)) return null;
            if (id.Length > 48 && (id[48] != '-' || !Positive(id[49..]))) return null;
            id = id[..28];
        }
        else
        {
            if (prefix == "run-" && id.Length > 33 && id[28..33] == ".log." && Positive(id[33..])) id = id[..32];
            string suffix = prefix == "run-" ? ".log" : ".jsonl";
            if (!id.EndsWith(suffix, StringComparison.Ordinal)) return null;
            id = id[..^suffix.Length];
            // Legacy names use local dates. Do not expire before the last Beijing write date.
            if (id.Length == 8 && Parse(id, "yyyyMMdd", out var legacy))
                return (id, written.Date > legacy ? written.Date : legacy);
        }
        if (id.Length == 28 && id[19] == '-' && id[20..].All(Uri.IsHexDigit) && Parse(id[..19], Stamp, out var start))
            return (id, start.Date);
        return null;
    }

    private static bool Positive(string value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) &&
        n > 0 && value == n.ToString(CultureInfo.InvariantCulture);

    public static HashSet<string> Retained(IEnumerable<(string Id, DateTime Day)> sessions, DateTimeOffset now, string current)
    {
        var cutoff = now.ToOffset(Beijing).AddHours(-4).Date.AddDays(-3);
        return sessions.Where(x => x.Day.Date > cutoff && x.Id != current).Select(x => x.Id)
            .Distinct().OrderDescending(StringComparer.Ordinal).Take(11).Append(current).ToHashSet();
    }

    private static bool Parse(string value, string format, out DateTime date) =>
        DateTime.TryParseExact(value, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
}
