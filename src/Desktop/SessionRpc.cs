using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using Apap.Windows;

namespace Apap.Desktop;

internal sealed partial class SessionRpc : IAsyncDisposable
{
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    private const byte StopSignal = 1, PulseSignal = 2, ButtonSignal = 3, FeedbackSignal = 4, F11Signal = 5,
        DisconnectSignal = 6, ExitSignal = 7, MarkSignal = 8;
    private readonly NamedPipeServerStream _pipe;
    private readonly NamedPipeServerStream _urgent;
    private readonly SessionPeer _worker;
    private readonly CancellationTokenSource _end = new();
    private readonly SemaphoreSlim _send = new(1, 1);
    private readonly SemaphoreSlim _signal = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<Result>> _pending = new();
    private long _sequence;
    private int _epoch;
    public int Epoch => Volatile.Read(ref _epoch);
    public event Action? EpochChanged;
    private const int MaxPayload = 128 * 1024 * 1024;
    private long _heartbeatMaxMs;
    public long HeartbeatMaxMs => Volatile.Read(ref _heartbeatMaxMs);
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

    private SessionRpc(NamedPipeServerStream pipe, NamedPipeServerStream urgent, SessionPeer worker)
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
        Func<string, CancellationToken, Task<SessionPeer>> launch, CancellationToken token, string logSession)
    {
        if (!LogRetention.ValidSession(logSession)) throw new ArgumentException(nameof(logSession));
        string name = $"ApapNext-{Guid.NewGuid():N}";
        static NamedPipeServerStream Open(string path) => new(path, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, Options);
        var pipe = Open(name);
        NamedPipeServerStream? urgent = null;
        try
        {
            urgent = Open(name + "-stop");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            string data = Path.GetFullPath(root);
            if (data.Contains('"')) throw new ArgumentException(nameof(root));
            // Double trailing backslashes before the closing command-line quote.
            data += new string('\\', data.Length - data.TrimEnd('\\').Length);
            // The controller owns this handle through final Windows exit verification.
            var worker = await launch($"--next-child {name} {Environment.ProcessId} {sid} --data \"{data}\" --log-session {logSession}", timeout.Token);
            await Task.WhenAll(pipe.WaitForConnectionAsync(timeout.Token), urgent.WaitForConnectionAsync(timeout.Token))
                .ConfigureAwait(false);
            SessionPipe.Verify(worker, sid, pipe, urgent);
            await pipe.WriteAsync(new byte[] { 1 }, timeout.Token).ConfigureAwait(false);
            await ReadReady(pipe, timeout.Token, worker: true).ConfigureAwait(false);
            var link = new SessionRpc(pipe, urgent, worker);
            _ = Task.Run(() => link.Receive(pipe));
            _ = Task.Run(() => link.Receive(link._urgent));
            _ = Task.Run(link.Heartbeat);
            return link;
        }
        catch
        {
            pipe.Dispose();
            urgent?.Dispose();
            throw;
        }
    }

    internal sealed class StartupFailure(byte phase, int code) : Exception
    {
        internal string Key => phase == 2 ? "session.workerLock" : "session.workerInit";
        internal int Code => code;
    }

    private static async Task ReadReady(Stream pipe, CancellationToken token, bool worker = false)
    {
        byte[] ready = new byte[1];
        await pipe.ReadExactlyAsync(ready, token).ConfigureAwait(false);
        if (worker && ready[0] is 2 or 3)
        {
            var code = new byte[4];
            await pipe.ReadExactlyAsync(code, token).ConfigureAwait(false);
            throw new StartupFailure(ready[0], BitConverter.ToInt32(code));
        }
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

    private async Task Receive(Stream source)
    {
        try
        {
            while (true)
            {
                var header = await Read<Header>(source, _end.Token);
                if (header.Length is < 0 or > MaxPayload) throw new InvalidDataException();
                byte[] bytes = new byte[header.Length];
                await source.ReadExactlyAsync(bytes, _end.Token);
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
                long start = Environment.TickCount64;
                // Only one pulse is outstanding. ID zero is never allocated to a normal request.
                var reply = new TaskCompletionSource<Result>(TaskCreationOptions.RunContinuationsAsynchronously);
                _pending[0] = reply;
                try
                {
                    await Signal(PulseSignal);
                    await reply.Task.WaitAsync(TimeSpan.FromSeconds(15), _end.Token);
                }
                finally
                {
                    _pending.TryRemove(0, out _);
                    long elapsed = Environment.TickCount64 - start;
                    if (elapsed > HeartbeatMaxMs) Volatile.Write(ref _heartbeatMaxMs, elapsed);
                }
            }
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref _closing) != 0) { }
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

    public void InterruptSession(bool exiting) => Interrupt(exiting ? ExitSignal : DisconnectSignal);

    public void Emergency(bool feedback) => Interrupt(feedback ? F11Signal : StopSignal);

    // Preserve ordering with a following F11 without advancing the stop epoch.
    public void MarkAnomaly() => _ = Signal(MarkSignal);

    public void StopButton() => Interrupt(ButtonSignal);

    private void Interrupt(byte signal, long id = 0)
    {
        Interlocked.Increment(ref _epoch);
        _ = Signal(signal, id);
        EpochChanged?.Invoke();
    }

    // The export may only read the boundary after the worker sampled it. Never
    // queue a second emergency on the normal pipe behind an image or a start.
    public async Task FeedbackButton()
    {
        long id = Interlocked.Increment(ref _sequence);
        var waiter = new TaskCompletionSource<Result>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = waiter;
        try
        {
            Interrupt(FeedbackSignal, id);
            await waiter.Task.WaitAsync(TimeSpan.FromSeconds(15), _end.Token).ConfigureAwait(false);
        }
        finally { _pending.TryRemove(id, out _); }
    }

    private async Task Signal(byte signal, long id = 0)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_end.Token);
            timeout.CancelAfter(2000);
            await _signal.WaitAsync(timeout.Token).ConfigureAwait(false);
            byte[] frame = signal == FeedbackSignal ? [signal, .. BitConverter.GetBytes(id)] : [signal];
            try { await _urgent.WriteAsync(frame, timeout.Token).ConfigureAwait(false); }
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
        // Keep both streams open while the worker cancels in-flight image writes.
        // Closing on the exit acknowledgement can turn a normal stop into a broken pipe.
        using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12)))
        {
            try
            {
                await _worker.WaitForExitAsync(limit.Token).ConfigureAwait(false);
                if (_worker.ExitCode != 0)
                    Trace.TraceError("Worker {0} exited: 0x{1:X8}, pingMax={2} ms", WorkerPid, _worker.ExitCode, HeartbeatMaxMs);
            }
            catch (OperationCanceledException) when (limit.IsCancellationRequested) { throw new TimeoutException(); }
            finally { Break(new ObjectDisposedException(nameof(SessionRpc))); }
        }
    }
}
