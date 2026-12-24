using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;

namespace Apap.Core;

public sealed class DataError(string key, Exception? inner = null) : Exception(key, inner)
{
    public string Key { get; } = key;
}

public static class JsonFile
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, false) },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(
            System.Text.Unicode.UnicodeRanges.BasicLatin,
            System.Text.Unicode.UnicodeRanges.CjkUnifiedIdeographs,
            System.Text.Unicode.UnicodeRanges.CjkSymbolsandPunctuation,
            System.Text.Unicode.UnicodeRanges.HalfwidthandFullwidthForms),
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        MaxDepth = 48
    };
    private static readonly JsonSerializerOptions Pretty = new(Options) { WriteIndented = true };

    public static T Read<T>(string path) where T : class
    {
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<T>(stream, Options) ?? throw new DataError("error.json");
    }

    public static void Save<T>(string path, T value) => Write(path, file => JsonSerializer.Serialize(file, value, Pretty));

    public static void SaveSerialized(string path, string json, string? expected) =>
        Write(path, file => file.Write(Encoding.UTF8.GetBytes(json)), expected, expected != null);

    private static void Write(string path, Action<FileStream> write, string? expected = null, bool overwrite = true)
    {
        string destination = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        string writing = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(writing, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(file);
                file.Flush(true);
            }
            if (expected != null ? !File.Exists(destination) || File.ReadAllText(destination) != expected
                : !overwrite && File.Exists(destination))
                throw new DataError("storage.changed");
            File.Move(writing, destination, overwrite);
        }
        finally
        {
            if (File.Exists(writing)) File.Delete(writing);
        }
    }
}

public sealed record LogLine(DateTimeOffset Time, string Key, string Detail, string? Level = null, string? Hint = null);

public sealed class RecentLog : IDisposable
{
    private const int PartBytes = 16 * 1024 * 1024;
    private const int RetryBytes = 4 * 1024 * 1024;
    private const int QueueLimit = 8192;
    private const int LiveCapacity = 80;
    private const int ExportCapacity = 400;
    private const int IssueCapacity = 40;
    public Func<string, bool>? SessionFilter { get; init; }
    private readonly Queue<LogLine> _session = new(LiveCapacity);
    private readonly Queue<LogLine> _issues = new(IssueCapacity);
    private readonly List<LogLine> _context = new(17);
    private int _following;
    private LogLine? _focus;
    private readonly Queue<LogLine> _lines = new(ExportCapacity);
    private readonly Lock _gate = new();
    private readonly string? _path;
    public sealed record Snapshot(LogLine[] Recent, Task<Boundary> End, LogLine[] Issues, LogLine? Focus, LogLine[] Context);
    public Func<string, (string? Level, string? Hint)>? Classify { get; init; }
    public LogLine? Focus { get { lock (_gate) return _focus; } }
    public sealed record Boundary(int Part, long Length, int Missing, byte[][] Tail);
    private volatile Boundary _written = new(0, 0, 0, []);
    private readonly Channel<(LogLine? Line, TaskCompletionSource<Boundary>? Marker, int Dropped)>? _sink;
    private int _dropped;
    public string BackendId { get; } = Guid.NewGuid().ToString("N")[..12];
    public string SessionId { get; } = LogRetention.NewSession(DateTimeOffset.UtcNow);
    private readonly Task? _writer;
    private bool _disposed;

    public Action<LogLine>? OnAdded { get; set; }

    public RecentLog(string? logDirectory = null, string? session = null)
    {
        if (session != null)
            SessionId = LogRetention.ValidSession(session) ? session : throw new ArgumentException(nameof(session));
        if (!string.IsNullOrWhiteSpace(logDirectory))
        {
            _path = Path.Combine(Path.GetFullPath(logDirectory), $"run-{SessionId}.log");
            _sink = Channel.CreateBounded<(LogLine?, TaskCompletionSource<Boundary>?, int)>(
                new BoundedChannelOptions(QueueLimit + 16) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
            _writer = Task.Run(WriteLoopAsync);
        }
    }

    public static string ExceptionDetail(Exception error)
    {
        var cause = error.GetBaseException();
        var method = cause.TargetSite;
        string code = $"{cause.GetType().Name} 0x{cause.HResult:X8}";
        if (cause is System.ComponentModel.Win32Exception native) code += $" win32={native.NativeErrorCode}";
        return method == null ? code : $"{code} {method.DeclaringType?.FullName}.{method.Name}";
    }

    public void Add(string key, string detail = "", bool failure = false)
    {
        var (level, hint) = Classify?.Invoke(key) ?? default;
        var entry = new LogLine(DateTimeOffset.Now, key, detail, failure ? "error" : level, hint);
        lock (_gate)
        {
            _dirty = true;
            if (key == "device.captureRecovered" && _focus is { Level: "warning", Hint: "hint.capture" })
            {
                ClearFocus();
                _focus = _issues.LastOrDefault(x => x.Hint != "hint.capture");
                if (_focus != null)
                {
                    var tail = _lines.ToArray();
                    int index = Array.FindLastIndex(tail, x => ReferenceEquals(x, _focus));
                    if (index >= 0) _context.AddRange(tail.Skip(Math.Max(0, index - 10)).Take(Math.Min(index, 10) + 7));
                    else _context.Add(_focus);
                }
            }
            if (SessionFilter?.Invoke(key) == true)
            {
                if (_session.Count == LiveCapacity) _session.Dequeue();
                _session.Enqueue(entry);
                _sessionDirty = true;
            }
            if (entry.Level != null)
            {
                if (_issues.Count == IssueCapacity) _issues.Dequeue();
                _issues.Enqueue(entry);
                _issuesDirty = true;
            }
            // Keep a specific error visible after the live tail rolls over. Generic task
            // results and later recovery messages belong to its context.
            if (entry.Level == "error" || (entry.Level == "warning" && _focus?.Level != "error"))
            {
                _focus = entry;
                _context.Clear();
                _context.AddRange(_lines.TakeLast(_preceding));
                _following = 7;
            }
            if (_following > 0)
            {
                _context.Add(entry);
                _following--;
            }
            if (_lines.Count == ExportCapacity) _lines.Dequeue();
            _lines.Enqueue(entry);
            _preceding = Math.Min(10, _preceding + 1);
            // Reserve room for export boundaries even when the disk is stalled.
            if (_sink != null && (_sink.Reader.Count >= QueueLimit || !_sink.Writer.TryWrite((entry, null, 0)))) _dropped++;
        }
        try { OnAdded?.Invoke(entry); } catch { }
    }

    private bool _dirty = true;
    private bool _issuesDirty = true, _sessionDirty = true;
    private int _preceding;
    public sealed record LiveLog(LogLine[] Lines, LogLine[]? Issues, LogLine? Focus, LogLine[]? Session);

    public LiveLog? Live(bool incremental)
    {
        lock (_gate)
        {
            if (incremental && !_dirty) return null;
            var live = new LiveLog(_lines.TakeLast(LiveCapacity).ToArray(),
                !incremental || _issuesDirty ? _issues.ToArray() : null, _focus,
                !incremental || _sessionDirty ? _session.ToArray() : null);
            if (incremental) _dirty = _issuesDirty = _sessionDirty = false;
            return live;
        }
    }

    private void ClearFocus()
    {
        _focus = null;
        _following = 0;
        _context.Clear();
    }

    public void ResetIssues()
    {
        lock (_gate)
        {
            ClearFocus();
            _issues.Clear();
            _issuesDirty = true;
            _preceding = 0;
            _dirty = true;
        }
    }

    // Queue a byte boundary before screenshot encoding. Later events belong to the next export.
    public Snapshot MarkSession()
    {
        var marker = new TaskCompletionSource<Boundary>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_sink?.Writer.TryWrite((null, marker, _dropped)) != true) marker.SetResult(_written with { Missing = -1 });
            return new(_lines.ToArray(), marker.Task, _issues.ToArray(), _focus, _context.ToArray());
        }
    }

    private string PartPath(int part) => part == 0 ? _path! : $"{_path}.{part}";

    public List<int> CopySession(Stream destination, Boundary end)
    {
        byte[] buffer = new byte[65536];
        var failed = new List<int>();
        if (end.Part > 4) failed.Add(0);
        for (int part = Math.Max(0, end.Part - 4); part <= end.Part; part++)
        {
            if (part == end.Part && end.Length == 0) break;
            using var source = OpenPart(part);
            if (source == null) continue;
            long length = part == end.Part ? end.Length : source.Length;
            while (length > 0)
            {
                int count;
                try { count = source.Read(buffer, 0, (int)Math.Min(length, buffer.Length)); }
                catch (IOException) { count = 0; }
                if (count == 0) { failed.Add(part); break; }
                destination.Write(buffer, 0, count);
                length -= count;
            }
        }
        foreach (var bytes in end.Tail) destination.Write(bytes);
        return failed;

        FileStream? OpenPart(int part)
        {
            try
            {
                var path = PartPath(part);
                if (!LogRetention.SafeDirectory(Path.GetDirectoryName(path)!) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException();
                return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed.Add(part); return null; }
        }
    }

    private async Task WriteLoopAsync()
    {
        if (_sink == null || _path == null) return;
        var reader = _sink.Reader;
        TaskCompletionSource<Boundary>? pending = null;
        int part = 0, missing = 0;
        long length = 0;
        var retry = new Queue<byte[]>();
        int buffered = 0;
        var batch = new StringBuilder();
        string folder = Path.GetDirectoryName(_path)!;
        string marker = _path + ".incomplete";
        bool inherited = File.Exists(marker);
        bool ownsMarker = false;
        try
        {
            // Mode changes hand over the data lease. Continue the same launch's last part.
            try
            {
                if (!LogRetention.SafeDirectory(folder)) throw new IOException();
                if (!inherited)
                {
                    Directory.CreateDirectory(folder);
                    using var flag = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                    ownsMarker = true;
                }
                var last = LogHistory.Parts(folder).Where(x => x.Id == SessionId)
                    .OrderByDescending(x => x.Part).FirstOrDefault();
                if (last.File != null)
                {
                    part = last.Part;
                    length = last.File.Length;
                    TrimParts();
                    if (length > 0)
                    {
                        using var previous = last.File.OpenRead();
                        previous.Position = length - 1;
                        if (previous.ReadByte() != '\n') { retry.Enqueue([10]); buffered++; missing++; }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { missing++; }
            while (await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                batch.Clear();
                int count = 0, dropped = 0;
                while (count < 128 && reader.TryRead(out var entry))
                {
                    pending = entry.Marker;
                    dropped = entry.Dropped;
                    if (pending != null) break;
                    var item = entry.Line!;
                    batch.AppendLine($"{item.Time:yyyy-MM-dd HH:mm:ss.fff} [{item.Key}]{(string.IsNullOrEmpty(item.Detail) ? "" : " " + item.Detail)}");
                    count++;
                }
                if (count > 0)
                {
                    var bytes = Encoding.UTF8.GetBytes(batch.ToString());
                    if (buffered + bytes.Length > RetryBytes && retry.Count != 0) missing += count;
                    else { retry.Enqueue(bytes); buffered += bytes.Length; }
                }
                await DrainAsync().ConfigureAwait(false);
                _written = new(part, length, missing, []);
                pending?.TrySetResult(new(part, length, inherited ? -1 : missing + dropped, retry.ToArray()));
                pending = null;
            }
            if (retry.Count > 0) await DrainAsync().ConfigureAwait(false);
            if (ownsMarker && missing == 0 && _dropped == 0 && retry.Count == 0 && LogRetention.SafeDirectory(folder))
            {
                try { File.Delete(marker); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        finally
        {
            _sink.Writer.TryComplete();
            var fallback = new Boundary(part, length, -1, retry.ToArray());
            pending?.TrySetResult(fallback);
            while (reader.TryRead(out var entry)) entry.Marker?.TrySetResult(fallback);
        }

        void TrimParts()
        {
            if (part < 5) return;
            try
            {
                foreach (var old in LogHistory.Parts(folder).Where(x => x.Id == SessionId && x.Part <= part - 5))
                    old.File.Delete();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        async Task DrainAsync()
        {
            while (retry.TryPeek(out var bytes))
            {
                if (length > 0 && length + bytes.Length > PartBytes) { part++; length = 0; }
                if (!await AppendAsync(PartPath(part), length, bytes).ConfigureAwait(false)) break;
                if (length == 0) TrimParts();
                length += bytes.Length;
                buffered -= retry.Dequeue().Length;
            }
        }
    }

    private static async Task<bool> AppendAsync(string path, long offset, byte[] bytes)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                if (!LogRetention.SafeDirectory(Path.GetDirectoryName(path)!)) return false;
                if (offset == 0) Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return false;
                using var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
                if (stream.Length != offset) return false;
                stream.Position = offset;
                try { stream.Write(bytes); stream.Flush(); }
                catch (IOException) { stream.SetLength(offset); throw; }
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 0) await Task.Delay(100).ConfigureAwait(false);
            }
        }
        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _sink?.Writer.TryComplete();
        _writer?.GetAwaiter().GetResult();
    }
}
