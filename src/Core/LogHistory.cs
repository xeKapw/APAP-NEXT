using System.Text;

namespace Apap.Core;

public static class LogHistory
{
    private const int PageBytes = 64 * 1024;
    private const long Stride = 1L << 32;
    internal static IEnumerable<(FileInfo File, string Id, int Part)> Parts(string path)
    {
        if (!Directory.Exists(path) || !LogRetention.SafeDirectory(path)) yield break;
        foreach (var file in new DirectoryInfo(path).EnumerateFiles("run-*.log*"))
        {
            if (file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                LogRetention.Identify("run-", file.Name, file.LastWriteTimeUtc) is not { } session) continue;
            int part = file.Name.EndsWith(".log", StringComparison.Ordinal) ? 0 : int.Parse(file.Name.AsSpan(37));
            if (part < 1_000_000 && (part == 0 || file.Name.EndsWith($".log.{part}", StringComparison.Ordinal)))
                yield return (file, session.Id, part);
        }
    }

    // Cursor is an exclusive byte offset in a numbered part, never a user-supplied path.
    public static object Read(string root, string current, string? requested, long before)
    {
        var files = Parts(Path.Combine(root, "records", "logs")).ToArray();
        var sessions = files.Select(x => x.Id).Prepend(current).Distinct().OrderDescending(StringComparer.Ordinal).ToArray();
        var session = string.IsNullOrEmpty(requested) ? current : requested;
        if (!sessions.Contains(session) || before < 0) throw new DataError("logs.stale");
        foreach (var item in files.Where(x => x.Id == session).OrderByDescending(x => x.Part))
        {
            long start = item.Part * Stride;
            if (before > 0 && start >= before) continue;
            using var stream = item.File.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long end = Math.Min(stream.Length, before > 0 ? before - start : Stride - 1);
            if (end == 0) continue;
            long offset = Math.Max(0, end - PageBytes);
            stream.Position = offset;
            var bytes = new byte[end - offset];
            stream.ReadExactly(bytes);
            int first = 0;
            if (offset != 0)
            {
                int newline = Array.IndexOf(bytes, (byte)'\n');
                if (newline >= 0 && newline < bytes.Length - 1) first = newline + 1;
                else while (first < 4 && (bytes[first] & 0xc0) == 0x80) first++;
            }
            var lines = Encoding.UTF8.GetString(bytes.AsSpan(first)).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            long next = offset + first == 0 && !files.Any(x => x.Id == session && x.Part < item.Part) ? 0 : start + offset + first;
            return new { sessions, session, lines, before = next };
        }
        return new { sessions, session, lines = Array.Empty<string>(), before = 0 };
    }
}
