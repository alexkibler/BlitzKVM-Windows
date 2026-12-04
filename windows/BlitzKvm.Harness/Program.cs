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
        if (name == "connect")
            await output.WriteAsync(Protocol.Encode(FrameType.Event, JsonSerializer.SerializeToUtf8Bytes(new { type = "stats", stats = new { stats = new { RoundTripMs = 2.5, JitterMs = 1.25, PacketsLost = 3, PathRemote = "private-test-address" } } })));
        if (name == "disconnect")
            await output.WriteAsync(Protocol.Encode(FrameType.Event, JsonSerializer.SerializeToUtf8Bytes(new { type = "snapshot", snapshot = new SessionSnapshot { Phase = "connected", HIDReady = true, DeviceID = "stale-after-disconnect" } })));
        await output.FlushAsync();
    }
    return 0;
}

string? Value(string key) => args.SkipWhile(a => a != key).Skip(1).FirstOrDefault();
var address = Value("--address") ?? "http://127.0.0.1:8080";
var executable = Value("--engine") ?? Environment.GetEnvironmentVariable("BLITZKVM_ENGINE") ?? Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "blitzkvm-engine.exe" : "blitzkvm-engine");
int seconds = int.TryParse(Value("--seconds"), out var duration) ? duration : 15;
bool emulatorInput = args.Contains("--emulator-input");
bool emulatorExtras = args.Contains("--emulator-extras") || args.Contains("--cancel-upload-test");
var uri = new Uri(address);
if ((emulatorInput || emulatorExtras) && !(uri.IsLoopback && uri.Port is 8080 or 8084)) throw new ArgumentException("Mutation diagnostics require the explicit local emulator on port 8080 or 8084");
await using var engine = new EngineProcess(executable, Path.Combine(AppContext.BaseDirectory, "logs", "harness-engine.log"), !(emulatorInput || emulatorExtras));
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
    await engine.ConnectAsync(new("connect") { BaseURL = address, Password = Environment.GetEnvironmentVariable("BLITZKVM_PASSWORD"), DeviceID = emulatorInput || emulatorExtras ? "emu-jetkvm-001" : null, OfferH265 = !args.Contains("--h264"), AutoQuality = false, ClientRefresh = false, Audio = false, EnableDeviceAudio = false }, cancellation.Token);
    var watch = Stopwatch.StartNew();
    bool injected = false, crashed = false, extrasPassed = false;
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
            foreach (byte key in new byte[] { 0xe0, 0xe2, 0x4c }) engine.SendInput(Protocol.Key(key, true));
            await Task.Delay(120, cancellation.Token);
            foreach (byte key in new byte[] { 0x4c, 0xe2, 0xe0 }) engine.SendInput(Protocol.Key(key, false));
            await Task.Delay(50, cancellation.Token); await engine.ReleaseAllAsync();
            await engine.RunAsync(new("paste") { Text = "BlitzKVM test" }, cancellation.Token);
            await engine.RunAsync(new("requestKeyframe"), cancellation.Token);
            foreach (string level in new[] { "minimal", "low", "balanced", "high", "maximum" }) await engine.RunAsync(new("setQualityLevel") { QualityLevel = level }, cancellation.Token);
            await engine.RunAsync(new("setAutoQuality") { AutoQuality = true }, cancellation.Token);
            Console.WriteLine("cadPasteKeyframeQualityCommands=passed");
        }
        if (args.Contains("--crash-test") && units > 5 && !crashed)
        {
            crashed = true;
            if (engine.ProcessId is { } pid) Process.GetProcessById(pid).Kill();
        }
        if (emulatorExtras && engine.Connected && !extrasPassed)
        {
            var serialReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var echo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var serialText = new System.Text.StringBuilder();
            void State(SessionSnapshot s) { if (s.ActiveExtension == "serial-console" && s.Phase == "connected") serialReady.TrySetResult(); }
            void Event(JsonElement evt)
            {
                if (evt.TryGetProperty("type", out var type) && type.GetString() == "serial" && evt.TryGetProperty("text", out var text))
                { serialText.Append(text.GetString()); if (serialText.ToString().Contains("blitzkvm-serial-probe", StringComparison.Ordinal)) echo.TrySetResult(); }
            }
            engine.SnapshotChanged += State; engine.EventReceived += Event;
            string image = Path.Combine(Path.GetTempPath(), "blitzkvm-test-" + Guid.NewGuid().ToString("N") + ".iso");
            string filename = Path.GetFileName(image);
            try
            {
                await engine.RunAsync(new("setExtension") { Text = "serial-console" }, cancellation.Token);
                State(engine.Snapshot); await serialReady.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellation.Token);
                await engine.RunAsync(new("serialSend") { Text = "blitzkvm-serial-probe\n" }, cancellation.Token);
                await echo.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellation.Token);
                Console.WriteLine("serialEcho=passed");
                await File.WriteAllBytesAsync(image, new byte[4096], cancellation.Token);
                await engine.RunAsync(new("upload") { Path = image }, cancellation.Token);
                var listing = await engine.RunAsync(new("rpc") { Method = "listStorageFiles" }, cancellation.Token);
                if (!listing.GetProperty("result").GetProperty("files").EnumerateArray().Any(f => f.GetProperty("filename").GetString() == filename)) throw new InvalidDataException("Uploaded image absent from storage listing");
                await engine.RunAsync(new("rpc") { Method = "mountWithStorage", Params = JsonSerializer.SerializeToElement(new { filename, mode = "CDROM" }) }, cancellation.Token);
                var mounted = await engine.RunAsync(new("rpc") { Method = "getVirtualMediaState" }, cancellation.Token);
                if (mounted.GetProperty("result").GetProperty("filename").GetString() != filename) throw new InvalidDataException("Mount did not select the uploaded fixture");
                await engine.RunAsync(new("rpc") { Method = "unmountImage" }, cancellation.Token);
                await engine.RunAsync(new("rpc") { Method = "deleteStorageFile", Params = JsonSerializer.SerializeToElement(new { filename }) }, cancellation.Token);
                Console.WriteLine("mediaUploadListMountEjectCleanup=passed");
                // JetKVM audio setting through the engine's rpc pass-through; restores the original value.
                bool? original = DeviceAudio.Parse(await engine.RunAsync(DeviceAudio.Get(), cancellation.Token)) ?? throw new InvalidDataException("getAudioConfig returned no state");
                await engine.RunAsync(DeviceAudio.Set(false), cancellation.Token);
                if (DeviceAudio.Parse(await engine.RunAsync(DeviceAudio.Get(), cancellation.Token)) != false) throw new InvalidDataException("Device audio did not turn off");
                await engine.RunAsync(DeviceAudio.Set(true), cancellation.Token);
                bool? turnedOn = DeviceAudio.Parse(await engine.RunAsync(DeviceAudio.Get(), cancellation.Token));
                await engine.RunAsync(DeviceAudio.Set(original.Value), cancellation.Token);
                if (DeviceAudio.Parse(await engine.RunAsync(DeviceAudio.Get(), cancellation.Token)) != original) throw new InvalidDataException("Device audio was not restored");
                Console.WriteLine($"deviceAudioToggle=passed original={original} on={turnedOn}");
                if (args.Contains("--cancel-upload-test"))
                {
                    await using (var fixture = new FileStream(image, FileMode.Create)) fixture.SetLength(16 << 20);
                    long target = 0, firstSent = -1;
                    var progressed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    void Progress(JsonElement evt)
                    {
                        if (!evt.TryGetProperty("upload", out var p) || p.GetProperty("id").GetInt64() != Interlocked.Read(ref target)) return;
                        long sent = p.GetProperty("sent").GetInt64();
                        Interlocked.CompareExchange(ref firstSent, sent, -1);
                        if (sent > 0 && sent < p.GetProperty("total").GetInt64()) progressed.TrySetResult();
                    }
                    engine.EventReceived += Progress;
                    try
                    {
                        var uploading = engine.RunAsync(new("upload") { Path = image }, cancellation.Token, id => Interlocked.Exchange(ref target, id));
                        await progressed.Task.WaitAsync(TimeSpan.FromSeconds(8), cancellation.Token);
                        await engine.RunAsync(new("cancelUpload") { Target = target }, cancellation.Token);
                        try { await uploading; throw new InvalidDataException("Upload completed before cancellation; use a throttled emulator"); }
                        catch (IOException ex) when (ex.Message.Contains("upload cancelled", StringComparison.Ordinal)) { }
                        var partialList = await engine.RunAsync(new("rpc") { Method = "listStorageFiles" }, cancellation.Token);
                        var partial = partialList.GetProperty("result").GetProperty("files").EnumerateArray().Single(f => f.GetProperty("filename").GetString() == filename + ".incomplete").GetProperty("size").GetInt64();
                        Interlocked.Exchange(ref firstSent, -1);
                        await engine.RunAsync(new("upload") { Path = image }, cancellation.Token, id => Interlocked.Exchange(ref target, id));
                        if (Interlocked.Read(ref firstSent) < partial) throw new InvalidDataException("Resume did not preserve uploaded bytes");
                        await engine.RunAsync(new("rpc") { Method = "deleteStorageFile", Params = JsonSerializer.SerializeToElement(new { filename }) }, cancellation.Token);
                        Console.WriteLine("mediaCancelResume=passed");
                    }
                    finally { engine.EventReceived -= Progress; }
                }
                extrasPassed = true;
            }
            finally { engine.SnapshotChanged -= State; engine.EventReceived -= Event; File.Delete(image); }
        }
    }
    Console.WriteLine($"accessUnits={units} keyframes={keyframes} bytes={bytes} codec={(codec == 2 ? "H.265" : "H.264")} restarts={engine.RestartCount}");
    return units > 0 && connections > 0 && (!emulatorExtras || extrasPassed) && (!args.Contains("--crash-test") || engine.RestartCount > 0 && engine.Connected) ? 0 : 1;
}
catch (OperationCanceledException) { return 1; }
