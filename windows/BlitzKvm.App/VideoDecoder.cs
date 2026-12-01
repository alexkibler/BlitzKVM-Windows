using BlitzKvm.Core;
using FFmpeg.AutoGen;
using System.Runtime.InteropServices;
using System.Buffers;
using System.Diagnostics;

namespace BlitzKvm.App;

internal sealed class DecodedVideo : IDisposable
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Y { get; }
    public byte[] UV { get; }
    public bool FullRange { get; }
    public AccessUnit Unit { get; }
    public bool Hardware { get; }
    public long ReadyAt { get; set; }
    private int disposed;
    public DecodedVideo(int width, int height, bool fullRange, AccessUnit unit, bool hardware)
    {
        Width = width; Height = height; FullRange = fullRange; Unit = unit; Hardware = hardware;
        Y = ArrayPool<byte>.Shared.Rent(width * height);
        try { UV = ArrayPool<byte>.Shared.Rent(width * height / 2); }
        catch { ArrayPool<byte>.Shared.Return(Y); throw; }
    }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        ArrayPool<byte>.Shared.Return(Y); ArrayPool<byte>.Shared.Return(UV);
    }
}

/// <summary>Bounded compressed input, newest-only output. Native state belongs to the worker.</summary>
internal sealed unsafe class VideoDecoder : IDisposable
{
    private readonly DebugLog? log;
    private readonly object gate = new();
    private readonly Queue<(AccessUnit Unit, long Enqueued)> queue = new();
    // IPC delivers bursts after short scheduling/network pauses. Preserve references
    // while catching up, but bound both memory and time spent behind live video.
    private const int MaximumQueuedUnits = 60;
    private const long MaximumQueuedBytes = 32 * 1024 * 1024;
    private long queuedBytes;
    private readonly AutoResetEvent available = new(false);
    private readonly Thread thread;
    private readonly bool preferHardware;
    private readonly int diagnosticDelayMs;
    private volatile bool stopping;
    private bool waitKeyframe = true, flush;
    private long lastRequest;
    private int generation;
    private DecodedVideo? latest;
    private AVCodecContext* context;
    private AVFrame* frame;
    private AVFrame* transfer;
    private AVFrame* nv12;
    private AVPacket* packet;
    private SwsContext* scaler;
    private byte codec;
    private bool hardwareFailed;
    public long Decoded, Dropped, Errors, Received, QueueOverflows, KeyframeRequests, ArrivalPauses, DecodedPauses;
    public LatencySamples ArrivalGap { get; } = new();
    public LatencySamples DecodedGap { get; } = new();
    public LatencySamples QueueWait { get; } = new();
    private long lastArrival, lastDecoded;
    public LatencySamples ReceiptToDecoded { get; } = new();
    public LatencySamples DecodeWork { get; } = new();
    public string Mode { get; private set; } = "Waiting";
    public event Action? KeyframeNeeded;
    public event Action? FrameReady;
    public event Action<string>? Diagnostic;

    public VideoDecoder(string nativePath, bool preferHardware = true, int diagnosticDelayMs = 0, DebugLog? log = null)
    {
        this.log = log;
        this.preferHardware = preferHardware;
        this.diagnosticDelayMs = Math.Clamp(diagnosticDelayMs, 0, 1000);
        ffmpeg.RootPath = nativePath;
        ffmpeg.av_log_set_level(ffmpeg.AV_LOG_ERROR);
        if (ffmpeg.avcodec_version() >> 16 != 62 || ffmpeg.avutil_version() >> 16 != 60 || ffmpeg.swscale_version() >> 16 != 9)
            throw new InvalidOperationException("FFmpeg 8.1 shared x64 DLLs required (avcodec-62, avutil-60, swscale-9)");
        thread = new Thread(Work) { IsBackground = true, Name = "JetKVM video decode", Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    public void Submit(AccessUnit unit)
    {
        bool request = false;
        lock (gate)
        {
            if (stopping) return;
            long now = Stopwatch.GetTimestamp();
            if (lastArrival != 0)
            {
                double gap = Stopwatch.GetElapsedTime(lastArrival, now).TotalMilliseconds;
                ArrivalGap.Add(gap); if (gap >= 250) Interlocked.Increment(ref ArrivalPauses);
            }
            lastArrival = now; Interlocked.Increment(ref Received);
            if (log?.Enabled == true) log.Record("video_arrival", new { unit.Timestamp, codec = unit.Codec, unit.Keyframe, bytes = unit.AnnexB.Length, queued = queue.Count, queuedBytes });
            if (queue.Count >= MaximumQueuedUnits || queuedBytes + unit.AnnexB.Length > MaximumQueuedBytes ||
                (queue.TryPeek(out var oldest) && Stopwatch.GetElapsedTime(oldest.Enqueued, now).TotalMilliseconds > 250))
            {
                if (log?.Enabled == true) log.Record("queue_overflow", new { queued = queue.Count, queuedBytes });
                Interlocked.Increment(ref QueueOverflows);
                Interlocked.Add(ref Dropped, queue.Count); queue.Clear(); queuedBytes = 0; waitKeyframe = flush = true; generation++;
            }
            if (waitKeyframe && !unit.Keyframe) { Interlocked.Increment(ref Dropped); request = true; if (log?.Enabled == true) log.Record("waiting_for_keyframe"); }
            else { if (waitKeyframe) flush = true; waitKeyframe = false; queue.Enqueue((unit, now)); queuedBytes += unit.AnnexB.Length; available.Set(); }
        }
        if (request) RequestKeyframe();
    }
    public DecodedVideo? TakeLatest() => Interlocked.Exchange(ref latest, null);
    public void Reset()
    {
        if (log?.Enabled == true) log.Record("decoder_reset");
        lock (gate) { queue.Clear(); queuedBytes = 0; lastArrival = lastDecoded = 0; waitKeyframe = flush = true; generation++; Interlocked.Exchange(ref latest, null)?.Dispose(); }
        RequestKeyframe();
    }
    private void RequestKeyframe()
    {
        long now = Environment.TickCount64;
        long prior = Interlocked.Read(ref lastRequest);
        if (now - prior < 250 || Interlocked.CompareExchange(ref lastRequest, now, prior) != prior) return;
        if (log?.Enabled == true) log.Record("keyframe_request"); Interlocked.Increment(ref KeyframeRequests); KeyframeNeeded?.Invoke();
    }
    private void Work()
    {
        try
        {
            frame = ffmpeg.av_frame_alloc(); transfer = ffmpeg.av_frame_alloc(); nv12 = ffmpeg.av_frame_alloc(); packet = ffmpeg.av_packet_alloc();
            while (!stopping)
            {
                AccessUnit? unit; bool reset; int epoch;
                lock (gate)
                {
                    if (queue.TryDequeue(out var pending))
                    {
                        unit = pending.Unit; queuedBytes -= unit.AnnexB.Length;
                        QueueWait.Add(Stopwatch.GetElapsedTime(pending.Enqueued).TotalMilliseconds);
                    }
                    else unit = null;
                    reset = flush;
                    // Do not consume a pending flush while the queue is empty.
                    if (unit is not null) flush = false;
                    epoch = generation;
                }
                if (unit is null) { available.WaitOne(100); continue; }
                if (diagnosticDelayMs > 0) Thread.Sleep(diagnosticDelayMs);
                try
                {
                    long workStarted = Stopwatch.GetTimestamp();
                    if (log?.Enabled == true) log.Record("decode_begin", new { unit.Timestamp, codec = unit.Codec, unit.Keyframe, reset, epoch });
                    if (context == null || codec != unit.Codec) Open(unit.Codec);
                    if (reset) ffmpeg.avcodec_flush_buffers(context);
                    Decode(unit, epoch);
                    double workMs = Stopwatch.GetElapsedTime(workStarted).TotalMilliseconds;
                    DecodeWork.Add(workMs); if (log?.Enabled == true) log.Record("decode_end", new { unit.Timestamp, workMs, mode = Mode });
                }
                catch (Exception ex)
                {
                    if (log?.Enabled == true) log.Record("decode_error", new { type = ex.GetType().Name, ex.HResult });
                    Interlocked.Increment(ref Errors);
                    Diagnostic?.Invoke("Decode recovery: " + ex.Message);
                    if (context != null && context->hw_device_ctx != null) { hardwareFailed = true; CloseCodec(); }
                    lock (gate) { queue.Clear(); queuedBytes = 0; waitKeyframe = flush = true; generation++; }
                    RequestKeyframe();
                }
            }
        }
        catch (Exception ex) { if (log?.Enabled == true) log.Record("decoder_stopped", new { type = ex.GetType().Name, ex.HResult }); Diagnostic?.Invoke("Video worker stopped: " + ex.Message); }
        finally
        {
            Interlocked.Exchange(ref latest, null)?.Dispose();
            CloseCodec();
            var p = packet; ffmpeg.av_packet_free(&p);
            var f = frame; ffmpeg.av_frame_free(&f); f = transfer; ffmpeg.av_frame_free(&f); f = nv12; ffmpeg.av_frame_free(&f);
            if (scaler != null) ffmpeg.sws_freeContext(scaler);
        }
    }
    private void Open(byte newCodec)
    {
        if (log?.Enabled == true) log.Record("codec_open", new { codec = newCodec, preferHardware, hardwareFailed });
        CloseCodec(); codec = newCodec;
        var decoder = ffmpeg.avcodec_find_decoder(newCodec == 2 ? AVCodecID.AV_CODEC_ID_HEVC : AVCodecID.AV_CODEC_ID_H264);
        if (decoder == null) throw new InvalidOperationException("Native FFmpeg lacks the requested decoder");
        context = ffmpeg.avcodec_alloc_context3(decoder);
        if (context == null) throw new OutOfMemoryException();
        context->flags |= ffmpeg.AV_CODEC_FLAG_LOW_DELAY;
        context->thread_count = 1;
        if (preferHardware && !hardwareFailed)
        {
            if (ffmpeg.av_hwdevice_ctx_create(&context->hw_device_ctx, AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA, null, null, 0) < 0)
                hardwareFailed = true;
        }
        Check(ffmpeg.avcodec_open2(context, decoder, null));
    }
    private void CloseCodec() { var c = context; ffmpeg.avcodec_free_context(&c); context = null; }
    private void Decode(AccessUnit unit, int epoch)
    {
        ffmpeg.av_packet_unref(packet);
        Check(ffmpeg.av_new_packet(packet, unit.AnnexB.Length));
        Marshal.Copy(unit.AnnexB, 0, (nint)packet->data, unit.AnnexB.Length);
        packet->pts = unit.ReceivedUnixNano;
        if (log?.Enabled == true) log.Record("avcodec_send_begin", new { unit.Timestamp });
        Check(ffmpeg.avcodec_send_packet(context, packet));
        if (log?.Enabled == true) log.Record("avcodec_send_end", new { unit.Timestamp });
        ffmpeg.av_packet_unref(packet);
        while (true)
        {
            int status = ffmpeg.avcodec_receive_frame(context, frame);
            if (status == ffmpeg.AVERROR(ffmpeg.EAGAIN) || status == ffmpeg.AVERROR_EOF) break;
            Check(status);
            AVFrame* source = frame;
            bool hw = frame->format == (int)AVPixelFormat.AV_PIX_FMT_D3D11;
            if (hw)
            {
                ffmpeg.av_frame_unref(transfer);
                long transferStarted = Stopwatch.GetTimestamp();
                if (log?.Enabled == true) log.Record("gpu_download_begin", new { unit.Timestamp });
                Check(ffmpeg.av_hwframe_transfer_data(transfer, frame, 0));
                if (log?.Enabled == true) log.Record("gpu_download_end", new { unit.Timestamp, ms = Stopwatch.GetElapsedTime(transferStarted).TotalMilliseconds });
                source = transfer;
            }
            if (source->width <= 0 || source->height <= 0 || source->width > 8192 || source->height > 8192 || (source->width & 1) != 0 || (source->height & 1) != 0)
                throw new InvalidDataException("Unsupported video dimensions");
            int w = source->width, h = source->height;
            bool full = frame->color_range == AVColorRange.AVCOL_RANGE_JPEG;
            if (source->format != (int)AVPixelFormat.AV_PIX_FMT_NV12)
            {
                if (log?.Enabled == true) log.Record("convert_nv12", new { unit.Timestamp, format = source->format });
                ffmpeg.av_frame_unref(nv12); nv12->format = (int)AVPixelFormat.AV_PIX_FMT_NV12; nv12->width = w; nv12->height = h;
                Check(ffmpeg.av_frame_get_buffer(nv12, 32));
                scaler = ffmpeg.sws_getCachedContext(scaler, w, h, (AVPixelFormat)source->format, w, h, AVPixelFormat.AV_PIX_FMT_NV12, (int)SwsFlags.SWS_FAST_BILINEAR, null, null, null);
                if (scaler == null) throw new InvalidOperationException("NV12 conversion unavailable");
                Check(ffmpeg.sws_scale(scaler, source->data, source->linesize, 0, h, nv12->data, nv12->linesize));
                source = nv12;
            }
            var image = new DecodedVideo(w, h, full, unit, hw);
            bool handedOff = false;
            try
            {
                for (int row = 0; row < h; row++) Marshal.Copy((nint)(source->data[0] + row * source->linesize[0]), image.Y, row * w, w);
                for (int row = 0; row < h / 2; row++) Marshal.Copy((nint)(source->data[1] + row * source->linesize[1]), image.UV, row * w, w);
                lock (gate)
                {
                    if (epoch == generation && !stopping)
                    {
                        image.ReadyAt = Stopwatch.GetTimestamp();
                        if (lastDecoded != 0)
                        {
                            double gap = Stopwatch.GetElapsedTime(lastDecoded, image.ReadyAt).TotalMilliseconds;
                            DecodedGap.Add(gap); if (gap >= 250) Interlocked.Increment(ref DecodedPauses);
                        }
                        lastDecoded = image.ReadyAt;
                        ReceiptToDecoded.Add((DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000L - unit.ReceivedUnixNano) / 1e6);
                        var replaced = Interlocked.Exchange(ref latest, image); replaced?.Dispose(); handedOff = true;
                        if (log?.Enabled == true) log.Record("frame_ready", new { unit.Timestamp, width = w, height = h, hardware = hw, replaced = replaced is not null });
                        Interlocked.Increment(ref Decoded); Mode = hw ? "D3D11VA" : "Software";
                    }
                }
            }
            finally { if (!handedOff) image.Dispose(); }
            if (handedOff) FrameReady?.Invoke();
            ffmpeg.av_frame_unref(frame);
        }
    }
    private static void Check(int status)
    {
        if (status >= 0) return;
        var bytes = stackalloc byte[256]; ffmpeg.av_strerror(status, bytes, 256);
        throw new InvalidOperationException(Marshal.PtrToStringUTF8((nint)bytes) ?? $"FFmpeg error {status}");
    }
    public void Dispose() { stopping = true; available.Set(); thread.Join(); available.Dispose(); }
}
