using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;

namespace BlitzKvm.Core;

/// <summary>Owns one helper. Events run on background workers; subscribers must hand off promptly.</summary>
public sealed class EngineProcess(string executable, string logPath, bool viewOnly = false, IReadOnlyList<string>? arguments = null) : IAsyncDisposable
{
    private sealed record WriteItem(byte[] Bytes, long InputEpoch = -1, long QueuedAt = 0);
    private readonly object gate = new();
    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> pending = new();
    private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Channel<WriteItem>? outgoing;
    private Task? supervisor;
    private Process? process;
    private EngineCommand? lastConnect;
    private long commandId, inputEpoch, connectAckId, disconnectAckId;
    private bool waitingForConnectAck;
    private bool connected;
    private int restarts;
    private long inputWritten, inputQueueTicks, maxInputQueueTicks;
    private TransportStats transportStats = new();
    private SessionSnapshot snapshot = new();
    public bool ViewOnly => viewOnly;
    public bool Connected { get { lock (gate) return connected; } }
    public SessionSnapshot Snapshot { get { lock (gate) return snapshot; } }
    public int RestartCount => Volatile.Read(ref restarts);
    public TransportStats TransportStats { get { lock (gate) return transportStats; } }
    public object InputQueueTiming => new { samples = Interlocked.Read(ref inputWritten), averageMs = Interlocked.Read(ref inputQueueTicks) * 1000.0 / Stopwatch.Frequency / Math.Max(1, Interlocked.Read(ref inputWritten)), maxMs = Interlocked.Read(ref maxInputQueueTicks) * 1000.0 / Stopwatch.Frequency };
    public int? ProcessId { get { lock (gate) return process?.Id; } }
    public event Action<SessionSnapshot>? SnapshotChanged;
    public event Action<AccessUnit>? VideoReceived;
    public event Action<AudioPacket>? AudioReceived;
    public event Action<JsonElement>? EventReceived;
    public event Action<string>? Diagnostic;
    public event Action? Restarted;

    public Task StartAsync(CancellationToken token = default)
    {
        lock (gate) supervisor ??= Task.Run(SuperviseAsync);
        return started.Task.WaitAsync(token);
    }

    public Task<JsonElement> ConnectAsync(EngineCommand command, CancellationToken token = default)
    {
        if (command.Cmd != "connect") throw new ArgumentException("Expected connect command", nameof(command));
        return RunAsync(command, token);
    }

    public async Task<JsonElement> RunAsync(EngineCommand command, CancellationToken token = default, Action<long>? assigned = null)
    {
        var id = Interlocked.Increment(ref commandId);
        command = command with { Id = id };
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            if (stop.IsCancellationRequested) throw new ObjectDisposedException(nameof(EngineProcess));
            if (command.Cmd == "connect")
            {
                if (viewOnly && (command.AutoQuality == true || command.QualityLevel is not null || command.ClientRefresh == true || command.EnableDeviceAudio == true))
                    throw new InvalidOperationException("View-only connection cannot change device settings");
                _ = Device.NormalizeAddress(command.BaseURL ?? throw new ArgumentException("A device address is required"));
                lastConnect = command with { Id = null }; connected = false; inputEpoch++;
                connectAckId = id; waitingForConnectAck = true;
            }
            bool control = command.Cmd is "connect" or "disconnect" or "reconnect" or "requestKeyframe" or "setVideoPaused" or "ping" or "setAudio";
            if (!control && (!connected || viewOnly)) throw new InvalidOperationException("Input/settings require a connected control session");
            if (command.Cmd is "disconnect" or "reconnect") { connected = false; inputEpoch++; }
            if (command.Cmd == "disconnect") { lastConnect = null; disconnectAckId = id; }
            if (command.Cmd == "setAutoQuality" && lastConnect is not null) lastConnect = lastConnect with { AutoQuality = command.AutoQuality, QualityLevel = command.AutoQuality == true ? null : snapshot.QualityLevel ?? lastConnect.QualityLevel };
            if (command.Cmd == "setQualityLevel" && lastConnect is not null) lastConnect = lastConnect with { AutoQuality = false, QualityLevel = command.QualityLevel };
            if (command.Cmd == "setAudio" && lastConnect is not null) lastConnect = lastConnect with { Audio = command.Audio };
            pending[id] = completion;
            assigned?.Invoke(id);
            if (outgoing is null || !outgoing.Writer.TryWrite(new(Protocol.Command(command))))
            {
                pending.TryRemove(id, out _);
                throw new IOException("Engine is restarting or its write queue is full");
            }
        }
        try { return await completion.Task.WaitAsync(TimeSpan.FromSeconds(command.Cmd == "upload" ? 3600 : 30), token); }
        finally { pending.TryRemove(id, out _); }
    }

    public bool SendInput(byte[] encodedFrame)
    {
        // Binary input only. Do not allow callers to bypass the command/view-only policy.
        if (encodedFrame.Length < 5 || encodedFrame[4] is < 0x11 or > 0x14) throw new ArgumentException("Expected binary input", nameof(encodedFrame));
        lock (gate)
        {
            if (!connected || viewOnly || outgoing is null) return false;
            if (outgoing.Writer.TryWrite(new(encodedFrame, inputEpoch, Stopwatch.GetTimestamp()))) return true;
            // Closing the session is safer than losing a key-up behind a congested pipe.
            connected = false; inputEpoch++;
            try { process?.Kill(); } catch (InvalidOperationException) { }
            return false;
        }
    }

    public async Task ReleaseAllAsync()
    {
        lock (gate) inputEpoch++;
        if (Connected && !viewOnly)
        {
            try { await RunAsync(new("releaseAll")); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException or OperationCanceledException) { }
        }
    }

    private async Task SuperviseAsync()
    {
        int delay = 500;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(logPath))!);
        try
        {
            while (!stop.IsCancellationRequested)
            {
                using var p = new Process { StartInfo = new(executable)
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
                }};
                using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                Task[] workers = [];
                try
                {
                    foreach (var argument in arguments ?? ["--log-level", "error"]) p.StartInfo.ArgumentList.Add(argument);
                    p.Start();
                    var queue = Channel.CreateBounded<WriteItem>(new BoundedChannelOptions(256) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
                    lock (gate)
                    {
                        process = p; outgoing = queue; connected = false; inputEpoch++;
                        if (lastConnect is not null)
                        {
                            connectAckId = Interlocked.Increment(ref commandId); waitingForConnectAck = true;
                            queue.Writer.TryWrite(new(Protocol.Command(lastConnect with { Id = connectAckId })));
                        }
                    }
                    workers = [ReadAsync(p.StandardOutput.BaseStream, lifetime.Token), WriteAsync(p.StandardInput.BaseStream, queue.Reader, lifetime.Token), LogAsync(p.StandardError, lifetime.Token)];
                    started.TrySetResult();
                    var exited = p.WaitForExitAsync(lifetime.Token);
                    var ended = await Task.WhenAny(workers.Append(exited));
                    if (ended.IsFaulted) await ended;
                    if (!p.HasExited) p.Kill();
                    await p.WaitForExitAsync(CancellationToken.None);
                    if (Connected) delay = 500;
                }
                catch (Exception ex) when (!stop.IsCancellationRequested)
                {
                    Diagnostic?.Invoke("Engine failure: " + ex.GetType().Name);
                    if (!started.Task.IsCompleted) { started.TrySetException(new IOException("Could not start engine", ex)); break; }
                }
                finally
                {
                    lock (gate) { outgoing?.Writer.TryComplete(); outgoing = null; connected = false; inputEpoch++; process = null; }
                    lifetime.Cancel();
                    try { if (!p.HasExited) p.Kill(); } catch (InvalidOperationException) { }
                    try { await Task.WhenAll(workers); } catch (Exception) { /* Pipe/cancellation faults end this generation. */ }
                    foreach (var entry in pending)
                        if (pending.TryRemove(entry.Key, out var waiter)) waiter.TrySetException(new IOException("Engine session ended"));
                }
                if (stop.IsCancellationRequested) break;
                lock (gate) snapshot = new() { Phase = "disconnected", Status = "Engine restarting" };
                SnapshotChanged?.Invoke(Snapshot);
                Interlocked.Increment(ref restarts);
                Restarted?.Invoke();
                await Task.Delay(delay, stop.Token);
                delay = Math.Min(delay * 2, 10000);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { started.TrySetCanceled(); }
    }

    private async Task WriteAsync(Stream stream, ChannelReader<WriteItem> queue, CancellationToken token)
    {
        await foreach (var item in queue.ReadAllAsync(token))
        {
            lock (gate) if (item.InputEpoch >= 0 && (!connected || item.InputEpoch != inputEpoch)) continue;
            await stream.WriteAsync(item.Bytes, token);
            await stream.FlushAsync(token);
            if (item.QueuedAt != 0)
            {
                long elapsed = Stopwatch.GetTimestamp() - item.QueuedAt;
                Interlocked.Increment(ref inputWritten); Interlocked.Add(ref inputQueueTicks, elapsed);
                long previous = Interlocked.Read(ref maxInputQueueTicks);
                while (elapsed > previous)
                {
                    long observed = Interlocked.CompareExchange(ref maxInputQueueTicks, elapsed, previous);
                    if (observed == previous) break;
                    previous = observed;
                }
            }
        }
    }

    private async Task ReadAsync(Stream stream, CancellationToken token)
    {
        while (await Protocol.ReadAsync(stream, token) is { } frame)
        {
            switch (frame.Type)
            {
                case FrameType.AccessUnit: VideoReceived?.Invoke(AccessUnit.Parse(frame.Payload)); break;
                case FrameType.Audio: AudioReceived?.Invoke(AudioPacket.Parse(frame.Payload)); break;
                case FrameType.Event:
                    using (var doc = JsonDocument.Parse(frame.Payload))
                    {
                        var root = doc.RootElement;
                        if (root.TryGetProperty("type", out var eventType) && eventType.GetString() == "stats" && root.TryGetProperty("stats", out var stats) && stats.TryGetProperty("stats", out var network))
                        {
                            var nextStats = network.Deserialize<TransportStats>() ?? new();
                            lock (gate) transportStats = nextStats;
                        }
                        if (root.TryGetProperty("type", out var type) && type.GetString() == "snapshot")
                        {
                            var next = root.GetProperty("snapshot").Deserialize<SessionSnapshot>() ?? new();
                            lock (gate)
                            {
                                // The old session may have queued a snapshot before our new connect was read.
                                if (waitingForConnectAck || lastConnect is null) continue;
                                bool now = next.Phase == "connected";
                                if (now != connected) inputEpoch++;
                                connected = now; snapshot = next;
                                if (now && lastConnect is not null)
                                    lastConnect = lastConnect with { DeviceID = next.DeviceID ?? lastConnect.DeviceID, CertSHA256 = next.CertSHA256 ?? lastConnect.CertSHA256 };
                            }
                            SnapshotChanged?.Invoke(next);
                        }
                        EventReceived?.Invoke(root.Clone());
                    }
                    break;
                case FrameType.RpcResult:
                case FrameType.CommandDone:
                    using (var doc = JsonDocument.Parse(frame.Payload))
                    {
                        var root = doc.RootElement;
                        SessionSnapshot? idle = null;
                        if (root.TryGetProperty("id", out var ack))
                        {
                            bool failed = root.TryGetProperty("error", out var failure) && !string.IsNullOrEmpty(failure.GetString());
                            lock (gate)
                            {
                                if (ack.GetInt64() == connectAckId && !failed) waitingForConnectAck = false;
                                if (ack.GetInt64() == disconnectAckId && !failed) { connected = false; snapshot = idle = new() { Phase = "idle", Status = "Disconnected" }; }
                            }
                        }
                        if (idle is not null) SnapshotChanged?.Invoke(idle);
                        if (root.TryGetProperty("id", out var id) && pending.TryRemove(id.GetInt64(), out var waiter))
                        {
                            if (root.TryGetProperty("error", out var error) && !string.IsNullOrEmpty(error.GetString()))
                                waiter.TrySetException(new IOException(error.GetString()));
                            else waiter.TrySetResult(root.Clone());
                        }
                    }
                    break;
            }
        }
    }

    private async Task LogAsync(StreamReader reader, CancellationToken token)
    {
        await using var file = new StreamWriter(new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.Read));
        while (await reader.ReadLineAsync(token) is { } line)
        {
            string? password;
            lock (gate) password = lastConnect?.Password;
            if (!string.IsNullOrEmpty(password)) line = line.Replace(password, "[redacted]", StringComparison.Ordinal);
            await file.WriteLineAsync(line.AsMemory(), token);
            await file.FlushAsync(token);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!stop.IsCancellationRequested)
        {
            try { if (supervisor is not null) await RunAsync(new("disconnect")).WaitAsync(TimeSpan.FromSeconds(2)); }
            catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException or OperationCanceledException) { }
            stop.Cancel();
        }
        if (supervisor is not null) await supervisor;
        lock (gate) { lastConnect = null; connected = false; }
    }
}
