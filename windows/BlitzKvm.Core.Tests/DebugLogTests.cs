using System.Text.Json;
using BlitzKvm.App;
using Xunit;

namespace BlitzKvm.Core.Tests;

public sealed class DebugLogTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "BlitzKvm-logging-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task DisabledDoesNotCreateFilesAndToggleFiltersRecords()
    {
        await using (var log = new DebugLog(directory)) { log.Record("excluded"); }
        Assert.False(Directory.Exists(directory));
        await using (var log = new DebugLog(directory))
        {
            log.SetEnabled(true); log.Record("included", new { count = 12 });
            log.SetEnabled(false); log.Record("excluded");
            log.SetEnabled(true); log.Record("resumed");
        }
        var kinds = ReadEntries().Select(e => e.GetProperty("kind").GetString()).ToArray();
        Assert.Contains("included", kinds); Assert.Contains("resumed", kinds);
        Assert.Contains("logging_disabled", kinds); Assert.Contains("logging_closed", kinds);
        Assert.DoesNotContain("excluded", kinds);
    }

    [Fact]
    public async Task ConcurrentWritersProduceCompleteJsonLinesAndFlushOnClose()
    {
        await using (var log = new DebugLog(directory))
        {
            log.SetEnabled(true);
            await Task.WhenAll(Enumerable.Range(0, 4).Select(worker => Task.Run(() =>
            { for (int frame = 0; frame < 100; frame++) log.Record("frame", new { worker, frame }); })));
            Assert.Equal(0, log.Dropped);
        }
        Assert.Equal(400, ReadEntries().Count(e => e.GetProperty("kind").GetString() == "frame"));
    }

    [Fact]
    public async Task RotationBoundsFilesAndRetainsLatestRecords()
    {
        await using (var log = new DebugLog(directory, partBytes: 256))
        {
            log.SetEnabled(true);
            for (int frame = 0; frame < 100; frame++) log.Record("frame", new { frame });
        }
        Assert.Equal(4, Directory.GetFiles(directory).Length);
        var entries = ReadEntries().ToArray();
        Assert.Contains(entries, e => e.GetProperty("kind").GetString() == "logging_closed");
        Assert.Contains(entries, e => e.GetProperty("kind").GetString() == "frame" && e.GetProperty("data").GetProperty("frame").GetInt32() == 99);
    }

    [Fact]
    public async Task FileFailureIsReportedWithoutPrivatePathOrCrashingCaller()
    {
        Directory.CreateDirectory(directory);
        string blocked = Path.Combine(directory, "private-device-details");
        await File.WriteAllTextAsync(blocked, "fixture");
        var log = new DebugLog(blocked);
        log.SetEnabled(true); log.Record("frame");
        await log.DisposeAsync();
        Assert.Equal("IOException", log.Failure);
    }

    private IEnumerable<JsonElement> ReadEntries() => Directory.GetFiles(directory, "*.jsonl")
        .SelectMany(File.ReadLines).Select(line => { using var doc = JsonDocument.Parse(line); return doc.RootElement.Clone(); });
    public void Dispose() { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
}
