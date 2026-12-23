using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using Apap.Windows;

namespace Apap.Desktop;

internal sealed partial class SessionRpc : IAsyncDisposable
{
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    private readonly NamedPipeServerStream _pipe;
    private readonly NamedPipeServerStream _urgent;
    private readonly Process _worker;
    private readonly CancellationTokenSource _end = new();
    private readonly SemaphoreSlim _send = new(1, 1);
    private readonly SemaphoreSlim _signal = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<Result>> _pending = new();
    private long _sequence;
    private int _epoch;
    public int Epoch => Volatile.Read(ref _epoch);
    private int _closing;
    private readonly Lock _lossLock = new();
    private string? _loss;
    private Action<string>? _lost;
    public int WorkerPid { get; }
    public event Action<string>? Lost
    {
        add
        {
            // The worker can exit between the handshake and controller subscription.
            string? reason;
            lock (_lossLock)
            {
                reason = _loss;
                if (reason == null) _lost += value;
            }
            if (reason != null && Volatile.Read(ref _closing) == 0) value?.Invoke(reason);
        }
        remove { lock (_lossLock) _lost -= value; }
    }

    private SessionRpc(NamedPipeServerStream pipe, NamedPipeServerStream urgent, Process worker)
    {
        _pipe = pipe;
        _urgent = urgent;
        _worker = worker;
        WorkerPid = worker.Id;
    }

    public static IDisposable LockData(string root) => new FileStream(
        Path.Combine(Directory.CreateDirectory(root).FullName, ".workbench.lock"),
        FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    public static async Task<SessionRpc> ConnectAsync(int sid, string root,
        Func<string, CancellationToken, Task<int>> launch, CancellationToken token)
    {
        string name = $"ApapNext-{Guid.NewGuid():N}";
        static NamedPipeServerStream Open(string path) => new(path, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, Options);
        var pipe = Open(name);
        NamedPipeServerStream? urgent = null;
        Process? worker = null;
        try
        {
            urgent = Open(name + "-stop");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            string data = Path.GetFullPath(root);
            if (data.Contains('"')) throw new ArgumentException(nameof(root));
            // Double trailing backslashes before the closing command-line quote.
            data += new string('\\', data.Length - data.TrimEnd('\\').Length);
            int pid = await launch($"--next-child {name} {Environment.ProcessId} {sid} --data \"{data}\"", timeout.Token);
            worker = Process.GetProcessById(pid);
            await Task.WhenAll(pipe.WaitForConnectionAsync(timeout.Token), urgent.WaitForConnectionAsync(timeout.Token))
                .ConfigureAwait(false);
            SessionPipe.Verify(worker, sid, pipe, urgent);
            await pipe.WriteAsync(new byte[] { 1 }, timeout.Token).ConfigureAwait(false);
            await ReadReady(pipe, timeout.Token).ConfigureAwait(false);
            var link = new SessionRpc(pipe, urgent, worker);
            _ = Task.Run(link.Receive);
            _ = Task.Run(link.Heartbeat);
            return link;
        }
        catch
        {
            pipe.Dispose();
            urgent?.Dispose();
            worker?.Dispose();
            throw;
        }
    }

    private static async Task ReadReady(Stream pipe, CancellationToken token)
    {
        byte[] ready = new byte[1];
        await pipe.ReadExactlyAsync(ready, token).ConfigureAwait(false);
        if (ready[0] != 1) throw new InvalidDataException();
    }

    // Length-prefixed JSON metadata; large images and WebView JSON travel as raw bytes.
    private sealed record Request(long Id, int Epoch, long Until, string Op, JsonElement Value);
    private sealed record Header(long Id, int Length, string? Type, string? Error);
    private sealed record Result(byte[] Bytes, string? Type = null);

    private static async Task Write<T>(Stream pipe, T value, CancellationToken token)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        await pipe.WriteAsync(BitConverter.GetBytes(bytes.Length), token).ConfigureAwait(false);
        await pipe.WriteAsync(bytes, token).ConfigureAwait(false);
    }

    private static async Task<T> Read<T>(Stream pipe, CancellationToken token) where T : class
    {
        byte[] size = new byte[4];
        await pipe.ReadExactlyAsync(size, token).ConfigureAwait(false);
        int length = BitConverter.ToInt32(size);
        if (length is <= 0 or > 64 * 1024 * 1024) throw new InvalidDataException();
        byte[] bytes = new byte[length];
        await pipe.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(bytes) ?? throw new InvalidDataException();
    }

    private async Task Receive()
    {
        try
        {
            while (true)
            {
                var header = await Read<Header>(_pipe, _end.Token);
                if (header.Length is < 0 or > 128 * 1024 * 1024) throw new InvalidDataException();
                byte[] bytes = new byte[header.Length];
                await _pipe.ReadExactlyAsync(bytes, _end.Token);
                if (!_pending.TryRemove(header.Id, out var waiter)) continue;
                if (header.Error != null) waiter.TrySetException(new DataError(header.Error));
                else waiter.TrySetResult(new(bytes, header.Type));
            }
        }
        catch (Exception ex) { Break(ex); }
    }

    private async Task Heartbeat()
    {
        try
        {
            while (true)
            {
                await Task.Delay(1000, _end.Token);
                if (Volatile.Read(ref _closing) != 0) return;
                await Ask("ping");
            }
        }
        catch (Exception ex) { Break(ex); }
    }

    private void Break(Exception error)
    {
        Action<string>? notify;
        lock (_lossLock)
        {
            if (_loss != null) return;
            _loss = error.GetType().Name;
            notify = _lost;
            _lost = null;
        }
        _end.Cancel();
        _urgent.Dispose();
        _pipe.Dispose();
        if (Volatile.Read(ref _closing) == 0) notify?.Invoke(_loss);
    }

    public void Emergency()
    {
        Interlocked.Increment(ref _epoch);
        _ = Signal();
    }

    private async Task Signal()
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_end.Token);
            timeout.CancelAfter(2000);
            await _signal.WaitAsync(timeout.Token).ConfigureAwait(false);
            try { await _urgent.WriteAsync(new byte[] { 1 }, timeout.Token).ConfigureAwait(false); }
            finally { _signal.Release(); }
        }
        catch (Exception ex) { Break(ex); }
    }

    private async Task<Result> Call(string op, object? value, int seconds, int? originalEpoch = null)
    {
        int epoch = originalEpoch ?? Epoch;
        if (op != "exit" && Volatile.Read(ref _closing) != 0) throw new ObjectDisposedException(nameof(SessionRpc));
        long id = Interlocked.Increment(ref _sequence);
        long until = Environment.TickCount64 + seconds * 1000L;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_end.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        var waiter = new TaskCompletionSource<Result>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = waiter;
        try
        {
            await _send.WaitAsync(timeout.Token).ConfigureAwait(false);
            try
            {
                var request = new Request(id, epoch, until, op, JsonSerializer.SerializeToElement(value));
                // A timeout must never leave half a frame on a reusable stream.
                await Write(_pipe, request, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) { Break(ex); throw; }
            finally { _send.Release(); }
            return await waiter.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!_end.IsCancellationRequested)
        {
            var error = new TimeoutException();
            if (op is not ("image" or "tick")) Break(error);
            throw error;
        }
        finally { _pending.TryRemove(id, out _); }
    }

    public async Task<string> Ask(string op, object? value = null, int seconds = 15, int? originalEpoch = null) =>
        Encoding.UTF8.GetString((await Call(op, value, seconds, originalEpoch).ConfigureAwait(false)).Bytes);

    public async Task<(byte[] Bytes, string ContentType)?> Image(Uri uri)
    {
        var result = await Call("image", uri.AbsoluteUri, 15).ConfigureAwait(false);
        return result.Type == null ? null : (result.Bytes, result.Type);
    }

    private Task? _dispose;
    public ValueTask DisposeAsync()
    {
        lock (_worker) return new(_dispose ??= Close());
    }

    private async Task Close()
    {
        Volatile.Write(ref _closing, 1);
        try
        {
            if (!_end.IsCancellationRequested) await Ask("exit", seconds: 2).ConfigureAwait(false);
        }
        catch (Exception ex) { Break(ex); }
        finally { Break(new ObjectDisposedException(nameof(SessionRpc))); }
        using (_worker)
        using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12)))
        {
            try { await _worker.WaitForExitAsync(limit.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (limit.IsCancellationRequested) { throw new TimeoutException(); }
        }
    }
}
