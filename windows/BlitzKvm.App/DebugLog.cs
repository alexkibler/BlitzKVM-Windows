using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace BlitzKvm.App;

/// <summary>Opt-in metadata only. Never pass commands, payloads, addresses or exception messages.</summary>
internal sealed class DebugLog : IAsyncDisposable
{
    private readonly Channel<object> entries;
    private readonly int partBytes;
    private readonly Task writer;
    private readonly long started = Stopwatch.GetTimestamp();
    private volatile bool enabled;
    private long dropped;
    public bool Enabled => enabled;
    public long Dropped => Interlocked.Read(ref dropped);
    private volatile string? failure;
    public string? Failure => failure;
    public string DirectoryPath { get; }

    public DebugLog(string? directory = null, int partBytes = 8 * 1024 * 1024, int capacity = 4096)
    {
        if (partBytes < 1) throw new ArgumentOutOfRangeException(nameof(partBytes));
        this.partBytes = partBytes;
        DirectoryPath = directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BlitzKvm", "diagnostics", $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        entries = Channel.CreateBounded<object>(new BoundedChannelOptions(capacity)
        { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
        writer = Task.Run(WriteAsync);
    }
    public void SetEnabled(bool value)
    {
        if (enabled == value) return;
        if (!value) Record("logging_disabled");
        enabled = value;
        if (value) Record("logging_enabled", new { version = typeof(DebugLog).Assembly.GetName().Version?.ToString(),
            processId = Environment.ProcessId, processors = Environment.ProcessorCount });
    }
    public void Record(string kind, object? data = null)
    {
        if (!enabled || Failure is not null) return;
        if (!entries.Writer.TryWrite(new { utc = DateTime.UtcNow, elapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            thread = Environment.CurrentManagedThreadId, kind, dropped = Dropped, data })) Interlocked.Increment(ref dropped);
    }
    private async Task WriteAsync()
    {
        StreamWriter? output = null;
        try
        {
            int part = 0; long bytes = 0;
            await foreach (var entry in entries.Reader.ReadAllAsync())
            {
                if (output is null || bytes >= partBytes)
                {
                    if (output is not null) await output.DisposeAsync();
                    Directory.CreateDirectory(DirectoryPath);
                    // Four rotating files, at most ~32 MiB per window/run.
                    output = new StreamWriter(Path.Combine(DirectoryPath, $"trace-{part++ % 4}.jsonl"), false, new UTF8Encoding(false)) { AutoFlush = true };
                    bytes = 0;
                }
                string line = JsonSerializer.Serialize(entry);
                await output.WriteLineAsync(line);
                bytes += Encoding.UTF8.GetByteCount(line) + 1;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Exception messages can contain private paths. Keep only the category.
            failure = ex.GetType().Name;
            entries.Writer.TryComplete();
        }
        finally { if (output is not null) { try { await output.DisposeAsync(); } catch (IOException) { } } }
    }
    public async ValueTask DisposeAsync()
    {
        Record("logging_closed"); enabled = false; entries.Writer.TryComplete();
        await writer;
    }
}
