using System.Diagnostics;
using System.Text.Json;
using BlitzKvm.Core;

namespace BlitzKvm.App;

/// <summary>Native decoder integration check without opening or focusing a window.</summary>
internal static class VideoProbe
{
    public static async Task<int> RunAsync(string[] args)
    {
        string? Value(string key) => args.SkipWhile(a => a != key).Skip(1).FirstOrDefault();
        int seconds = int.TryParse(Value("--seconds"), out int duration) ? duration : 10;
        int consumeDelay = int.TryParse(Value("--consume-delay-ms"), out int delay) ? Math.Clamp(delay, 1, 1000) : 5;
        string? reportPath = Value("--report");
        bool crashTest = args.Contains("--crash-test"), crashed = false;
        string error = "";
        long consumed = 0, recoveredFrames = 0; int width = 0, height = 0;
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(seconds + 35));
        await using var log = new DebugLog();
        log.SetEnabled(args.Contains("--verbose-logging"));
        int.TryParse(Value("--decode-delay-ms"), out int decodeDelay);
        using var decoder = new VideoDecoder(Value("--ffmpeg") ?? Environment.GetEnvironmentVariable("BLITZKVM_FFMPEG") ?? AppContext.BaseDirectory, !args.Contains("--software"), decodeDelay, log);
        await using var engine = new EngineProcess(Value("--engine") ?? Environment.GetEnvironmentVariable("BLITZKVM_ENGINE") ?? Path.Combine(AppContext.BaseDirectory, "blitzkvm-engine.exe"), Path.Combine(AppContext.BaseDirectory, "logs", $"video-probe-{Guid.NewGuid():N}.log"), true);
        decoder.Diagnostic += text => error = text;
        decoder.KeyframeNeeded += () => { if (engine.Connected) _ = RequestKeyframe(); };
        async Task RequestKeyframe() { try { await engine.RunAsync(new("requestKeyframe"), cancel.Token); } catch (Exception ex) { error = ex.Message; } }
        engine.VideoReceived += decoder.Submit;
        engine.Restarted += decoder.Reset;
        try
        {
            await engine.StartAsync(cancel.Token);
            await engine.ConnectAsync(new("connect") { BaseURL = Value("--address") ?? "http://127.0.0.1:8080", Password = Environment.GetEnvironmentVariable("BLITZKVM_PASSWORD"), DeviceID = Value("--device-id"), CertSHA256 = Value("--cert-pin"), OfferH265 = !args.Contains("--h264"), AutoQuality = false, ClientRefresh = false, Audio = false, EnableDeviceAudio = false }, cancel.Token);
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed.TotalSeconds < seconds)
            {
                using var frame = decoder.TakeLatest();
                if (frame is not null) { consumed++; width = frame.Width; height = frame.Height; if (engine.RestartCount > 0) recoveredFrames++; }
                if (crashTest && !crashed && consumed > 0 && watch.Elapsed.TotalSeconds >= seconds / 3.0 && engine.ProcessId is { } pid)
                {
                    // Only this probe's owned helper; never a device reboot or arbitrary PID.
                    Process.GetProcessById(pid).Kill(); crashed = true;
                }
                await Task.Delay(consumeDelay, cancel.Token);
            }
        }
        catch (Exception ex) { error = ex.Message; }
        var report = new { connected = engine.Connected, phase = engine.Snapshot.Phase, status = engine.Snapshot.Status, certificatePinned = !string.IsNullOrEmpty(engine.Snapshot.CertSHA256), decoded = decoder.Decoded, consumed, recoveredFrames, restarts = engine.RestartCount, decodeErrors = decoder.Errors, dropped = decoder.Dropped, mode = decoder.Mode, width, height, receiptToDecoded = decoder.ReceiptToDecoded.Snapshot(), decodeWork = decoder.DecodeWork.Snapshot(), receivedUnits = decoder.Received, queueOverflows = decoder.QueueOverflows, arrivalPauses = decoder.ArrivalPauses, decodedPauses = decoder.DecodedPauses, keyframeRequests = decoder.KeyframeRequests, arrivalGap = decoder.ArrivalGap.Snapshot(), decodedGap = decoder.DecodedGap.Snapshot(), queueWait = decoder.QueueWait.Snapshot(), error };
        if (reportPath is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
            await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(report));
        }
        return report.connected && consumed > 0 && decoder.Errors == 0 && (!crashTest || crashed && recoveredFrames > 0) ? 0 : 1;
    }
}
