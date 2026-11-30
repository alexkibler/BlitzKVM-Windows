using System.Runtime.InteropServices;
using BlitzKvm.Core;
using Concentus;
using NAudio.Wave;

namespace BlitzKvm.App;

internal sealed class AudioPlayer : IDisposable
{
    private readonly AudioJitterBuffer jitter = new();
    private readonly AutoResetEvent available = new(false);
    private readonly Thread worker;
    private readonly bool muted;
    private volatile bool enabled, stopping;
    private int resetGeneration;
    public long DecodedPackets, Samples, Errors, Concealed;
    public int Peak { get; private set; }
    public string Codec { get; private set; } = "—";
    public event Action<string>? Diagnostic;

    public AudioPlayer(bool muted = false)
    {
        this.muted = muted;
        worker = new Thread(Work) { IsBackground = true, Name = "JetKVM audio" };
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
    }
    public void SetEnabled(bool on) { enabled = on; if (!on) Reset(); available.Set(); }
    public void Receive(AudioPacket packet) { if (enabled && !stopping) { jitter.Add(packet, Environment.TickCount64); available.Set(); } }
    public void Reset() { jitter.Reset(); Interlocked.Increment(ref resetGeneration); available.Set(); }
    private void Work()
    {
        IOpusDecoder? opus = null;
        WasapiPlayer? player = null;
        BufferedWaveProvider? buffer = null;
        var pcm = new short[5760 * 2];
        int stream = -1, generation = -1, lastFrames = 960;
        byte codec = 0;
        Exception? playbackFailure = null;
        long lastPacket = 0, retryAt = 0;
        try
        {
            while (!stopping)
            {
                try
                {
                    if (Interlocked.Exchange(ref playbackFailure, null) is { } failure) throw new IOException("WASAPI playback stopped", failure);
                    if (generation != Volatile.Read(ref resetGeneration) || stream != jitter.Generation)
                    {
                        generation = Volatile.Read(ref resetGeneration); stream = jitter.Generation;
                        opus?.ResetState(); buffer?.ClearBuffer();
                    }
                    if (!enabled || Environment.TickCount64 - lastPacket > 3000)
                    {
                        player?.Stop(); player?.Dispose(); player = null; buffer = null;
                    }
                    if (!enabled || Environment.TickCount64 < retryAt || !jitter.TryTake(Environment.TickCount64, out var packet)) { available.WaitOne(5); continue; }
                    int frames;
                    if (packet is null)
                    {
                        Concealed++;
                        if (codec == 1 && opus is not null) frames = opus.Decode(ReadOnlySpan<byte>.Empty, pcm.AsSpan(), lastFrames);
                        else { frames = lastFrames; Array.Clear(pcm, 0, frames * 2); }
                    }
                    else
                    {
                        if (packet.Codec != codec) { codec = packet.Codec; opus?.Dispose(); opus = null; buffer?.ClearBuffer(); }
                        if (codec == 1)
                        {
                            opus ??= OpusCodecFactory.CreateDecoder(48000, 2);
                            frames = opus.Decode(packet.Data.AsSpan(), pcm.AsSpan(), 5760);
                            Codec = "Opus";
                        }
                        else
                        {
                            if (packet.Data.Length > 960) throw new InvalidDataException("PCMU packet exceeds 120 ms");
                            frames = packet.Data.Length * 6;
                            for (int i = 0; i < packet.Data.Length; i++)
                            {
                                short sample = AudioJitterBuffer.DecodeMuLaw(packet.Data[i]);
                                for (int repeat = 0; repeat < 6; repeat++) { pcm[(i * 6 + repeat) * 2] = sample; pcm[(i * 6 + repeat) * 2 + 1] = sample; }
                            }
                            Codec = "PCMU";
                        }
                        lastFrames = frames; lastPacket = Environment.TickCount64; DecodedPackets++;
                    }
                    if (player is null)
                    {
                        buffer = new(new WaveFormat(48000, 16, 2), TimeSpan.FromMilliseconds(120)) { ReadFully = true, DiscardOnBufferOverflow = true };
                        player = new WasapiPlayerBuilder().WithDefaultDeviceStreamRouting().WithLatency(30).WithMmcssThreadPriority("Pro Audio").BuildAsync().GetAwaiter().GetResult();
                        player.PlaybackStopped += (_, e) => { if (e.Exception is not null) { Interlocked.Exchange(ref playbackFailure, e.Exception); available.Set(); } };
                        player.Init(buffer); player.Play();
                    }
                    // Drop old audio if output stalled rather than accumulating audible latency.
                    if (buffer!.BufferedDuration.TotalMilliseconds > 80) buffer.ClearBuffer();
                    for (int i = 0; i < frames * 2; i++) Peak = Math.Max(Peak, Math.Abs((int)pcm[i]));
                    if (muted) Array.Clear(pcm, 0, frames * 2);
                    buffer.AddSamples(MemoryMarshal.AsBytes(pcm.AsSpan(0, frames * 2))); Samples += frames;
                }
                catch (Exception ex)
                {
                    Errors++; Diagnostic?.Invoke("Audio: " + ex.Message);
                    try { player?.Dispose(); } catch (Exception) { }
                    player = null; buffer = null; jitter.Reset(); opus?.ResetState(); retryAt = Environment.TickCount64 + 1000;
                }
            }
        }
        finally { player?.Dispose(); opus?.Dispose(); }
    }
    public void Dispose() { stopping = true; available.Set(); worker.Join(); available.Dispose(); }
}
