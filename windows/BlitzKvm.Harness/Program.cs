using BlitzKvm.Core;
using System.Diagnostics;
using System.Text.Json;

if (args.Contains("--fake-engine"))
{
    var input = Console.OpenStandardInput(); var output = Console.OpenStandardOutput();
    while (await Protocol.ReadAsync(input) is { } frame)
    {
        if (frame.Type != FrameType.Command) continue;
        using var doc = JsonDocument.Parse(frame.Payload);
        var root = doc.RootElement;
        var name = root.GetProperty("cmd").GetString();
        if (name == "crash") return 17;
        if (name == "ping") continue; // Deliberately never replies, for supervisor failure tests.
        long id = root.GetProperty("id").GetInt64();
        if (name == "connect")
            await output.WriteAsync(Protocol.Encode(FrameType.Event, JsonSerializer.SerializeToUtf8Bytes(new { type = "snapshot", snapshot = new SessionSnapshot { Phase = "connected", HIDReady = true, DeviceID = "stale-session" } })));
        await output.WriteAsync(Protocol.Encode(FrameType.CommandDone, JsonSerializer.SerializeToUtf8Bytes(new { id })));
        if (name == "connect")
            await output.WriteAsync(Protocol.Encode(FrameType.Event, JsonSerializer.SerializeToUtf8Bytes(new { type = "snapshot", snapshot = new SessionSnapshot { Phase = "connected", HIDReady = true, DeviceID = "fake-identity" } })));
        if (name == "disconnect") return 0;
        await output.FlushAsync();
    }
    return 0;
}

string? Value(string key) => args.SkipWhile(a => a != key).Skip(1).FirstOrDefault();
var address = Value("--address") ?? "http://127.0.0.1:8080";
var executable = Value("--engine") ?? Environment.GetEnvironmentVariable("BLITZKVM_ENGINE") ?? Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "blitzkvm-engine.exe" : "blitzkvm-engine");
int seconds = int.TryParse(Value("--seconds"), out var duration) ? duration : 15;
bool emulatorInput = args.Contains("--emulator-input");
var uri = new Uri(address);
if (emulatorInput && !(uri.IsLoopback && uri.Port == 8080)) throw new ArgumentException("Input diagnostic requires the explicit local emulator on port 8080");
await using var engine = new EngineProcess(executable, Path.Combine(AppContext.BaseDirectory, "logs", "harness-engine.log"), !emulatorInput);
long units = 0, bytes = 0, keyframes = 0;
int connections = 0;
byte codec = 0;
engine.SnapshotChanged += s =>
{
    if (s.Phase == "connected") Interlocked.Increment(ref connections);
    Console.WriteLine($"state={s.Phase} hid={s.HIDReady} video={s.VideoReady} size={s.VideoWidth}x{s.VideoHeight}");
};
engine.VideoReceived += unit => { Interlocked.Increment(ref units); Interlocked.Add(ref bytes, unit.AnnexB.Length); if (unit.Keyframe) Interlocked.Increment(ref keyframes); codec = unit.Codec; };
engine.Diagnostic += Console.WriteLine;
using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(seconds + 40));
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
try
{
    await engine.StartAsync(cancellation.Token);
    await engine.ConnectAsync(new("connect") { BaseURL = address, Password = Environment.GetEnvironmentVariable("BLITZKVM_PASSWORD"), OfferH265 = !args.Contains("--h264"), AutoQuality = false, ClientRefresh = false, Audio = false, EnableDeviceAudio = false }, cancellation.Token);
    var watch = Stopwatch.StartNew();
    bool injected = false, crashed = false;
    while (watch.Elapsed < TimeSpan.FromSeconds(seconds))
    {
        await Task.Delay(100, cancellation.Token);
        if (emulatorInput && engine.Connected && !injected)
        {
            injected = true;
            engine.SendInput(Protocol.Key(0x04, true)); await Task.Delay(80, cancellation.Token); engine.SendInput(Protocol.Key(0x04, false));
            engine.SendInput(Protocol.AbsolutePointer(16384, 16384, 1)); await Task.Delay(40, cancellation.Token); engine.SendInput(Protocol.AbsolutePointer(32767, 32767, 0));
            engine.SendInput(Protocol.Wheel(1, -1));
            await Task.Delay(100, cancellation.Token);
            await engine.ReleaseAllAsync();
        }
        if (args.Contains("--crash-test") && units > 5 && !crashed)
        {
            crashed = true;
            if (engine.ProcessId is { } pid) Process.GetProcessById(pid).Kill();
        }
    }
    Console.WriteLine($"accessUnits={units} keyframes={keyframes} bytes={bytes} codec={(codec == 2 ? "H.265" : "H.264")} restarts={engine.RestartCount}");
    return units > 0 && connections > 0 && (!args.Contains("--crash-test") || engine.RestartCount > 0 && engine.Connected) ? 0 : 1;
}
catch (OperationCanceledException) { return 1; }
