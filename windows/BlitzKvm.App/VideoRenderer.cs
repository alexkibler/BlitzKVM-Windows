using System.Diagnostics;
using BlitzKvm.Core;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using static Vortice.Direct3D11.D3D11;
using static Vortice.DXGI.DXGI;

namespace BlitzKvm.App;

internal sealed unsafe class VideoRenderer : IDisposable
{
    private readonly DebugLog? log;
    private readonly ID3D11Device device;
    private readonly ID3D11DeviceContext context;
    private readonly IDXGISwapChain1 swap;
    private readonly ID3D11VertexShader vertex;
    private readonly ID3D11PixelShader pixelLimited, pixelFull;
    private readonly ID3D11SamplerState sampler;
    private ID3D11RenderTargetView? target;
    private ID3D11Texture2D? yTexture, uvTexture;
    private ID3D11ShaderResourceView? yView, uvView;
    private int width, height, sourceWidth, sourceHeight;
    private bool fullRange;
    public VideoRect Layout => VideoRect.Fit(width, height, sourceWidth, sourceHeight);

    public VideoRenderer(nint hwnd, int width, int height, DebugLog? log = null)
    {
        this.log = log;
        if (D3D11CreateDevice(nint.Zero, DriverType.Hardware, DeviceCreationFlags.BgraSupport,
            [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0], out device, out _, out context).Failure)
            D3D11CreateDevice(nint.Zero, DriverType.Warp, DeviceCreationFlags.BgraSupport,
                [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0], out device, out _, out context).CheckError();
        using var factory = CreateDXGIFactory2<IDXGIFactory2>(false);
        swap = factory.CreateSwapChainForHwnd(device, hwnd, new SwapChainDescription1
        {
            Width = (uint)Math.Max(1, width), Height = (uint)Math.Max(1, height), Format = Format.B8G8R8A8_UNorm,
            BufferCount = 2, BufferUsage = Usage.RenderTargetOutput, SampleDescription = new(1, 0),
            SwapEffect = SwapEffect.FlipDiscard, Scaling = Scaling.Stretch, AlphaMode = AlphaMode.Ignore
        });
        factory.MakeWindowAssociation(hwnd, WindowAssociationFlags.IgnoreAltEnter).CheckError();
        using (var latency = device.QueryInterface<IDXGIDevice1>()) latency.MaximumFrameLatency = 1;
        const string source = """
            Texture2D<float> Y : register(t0); Texture2D<float2> UV : register(t1);
            SamplerState sampleLinear : register(s0);
            struct V { float4 position : SV_POSITION; float2 uv : TEXCOORD; };
            V vs(uint id : SV_VertexID) {
                V o; o.uv = float2((id << 1) & 2, id & 2);
                o.position = float4(o.uv * float2(2,-2) + float2(-1,1),0,1); return o;
            }
            float4 limited(V i) : SV_TARGET {
                float y = (Y.Sample(sampleLinear,i.uv) - 16.0/255.0) * (255.0/219.0);
                float2 c = (UV.Sample(sampleLinear,i.uv) - 128.0/255.0) * (255.0/224.0);
                return float4(saturate(float3(y+1.402*c.y,y-0.344136*c.x-0.714136*c.y,y+1.772*c.x)),1);
            }
            float4 full(V i) : SV_TARGET {
                float y = Y.Sample(sampleLinear,i.uv); float2 c = UV.Sample(sampleLinear,i.uv)-128.0/255.0;
                return float4(saturate(float3(y+1.402*c.y,y-0.344136*c.x-0.714136*c.y,y+1.772*c.x)),1);
            }
            """;
        vertex = device.CreateVertexShader(Compiler.Compile(source, "vs", "video", "vs_5_0").Span);
        pixelLimited = device.CreatePixelShader(Compiler.Compile(source, "limited", "video", "ps_5_0").Span);
        pixelFull = device.CreatePixelShader(Compiler.Compile(source, "full", "video", "ps_5_0").Span);
        sampler = device.CreateSamplerState(new SamplerDescription(Filter.MinMagMipLinear, TextureAddressMode.Clamp, TextureAddressMode.Clamp, TextureAddressMode.Clamp));
        Resize(width, height);
    }
    public void Resize(int w, int h)
    {
        if (w <= 0 || h <= 0) return;
        if (log?.Enabled == true) log.Record("renderer_resize", new { width = w, height = h });
        context.OMSetRenderTargets((ID3D11RenderTargetView)null!);
        target?.Dispose(); target = null;
        swap.ResizeBuffers(2, (uint)w, (uint)h, Format.B8G8R8A8_UNorm, SwapChainFlags.None).CheckError();
        using var back = swap.GetBuffer<ID3D11Texture2D>(0);
        target = device.CreateRenderTargetView(back);
        width = w; height = h;
        Redraw();
    }
    public void Clear()
    {
        context.PSSetShaderResource(0, null!); context.PSSetShaderResource(1, null!);
        yView?.Dispose(); uvView?.Dispose(); yTexture?.Dispose(); uvTexture?.Dispose();
        yView = uvView = null; yTexture = uvTexture = null; sourceWidth = sourceHeight = 0;
        if (target is not null) { context.ClearRenderTargetView(target, new Color4(0, 0, 0, 1)); swap.Present(0, PresentFlags.None).CheckError(); }
    }
    public void Draw(DecodedVideo frame)
    {
        if (target is null) return;
        if (sourceWidth != frame.Width || sourceHeight != frame.Height)
        {
            yView?.Dispose(); uvView?.Dispose(); yTexture?.Dispose(); uvTexture?.Dispose();
            sourceWidth = frame.Width; sourceHeight = frame.Height;
            yTexture = device.CreateTexture2D(new Texture2DDescription(Format.R8_UNorm, (uint)sourceWidth, (uint)sourceHeight, 1, 1, BindFlags.ShaderResource));
            uvTexture = device.CreateTexture2D(new Texture2DDescription(Format.R8G8_UNorm, (uint)sourceWidth / 2, (uint)sourceHeight / 2, 1, 1, BindFlags.ShaderResource));
            yView = device.CreateShaderResourceView(yTexture); uvView = device.CreateShaderResourceView(uvTexture);
        }
        context.PSSetShaderResource(0, null!); context.PSSetShaderResource(1, null!);
        long uploadStarted = Stopwatch.GetTimestamp();
        if (log?.Enabled == true) log.Record("upload_begin");
        fixed (byte* y = frame.Y, uv = frame.UV)
        {
            context.UpdateSubresource(yTexture!, 0, null, (nint)y, (uint)sourceWidth, 0);
            context.UpdateSubresource(uvTexture!, 0, null, (nint)uv, (uint)sourceWidth, 0);
        }
        if (log?.Enabled == true) log.Record("upload_end", new { ms = Stopwatch.GetElapsedTime(uploadStarted).TotalMilliseconds });
        fullRange = frame.FullRange;
        Redraw();
    }
    public void Redraw()
    {
        if (target is null || yView is null || uvView is null) return;
        context.OMSetRenderTargets(target);
        context.ClearRenderTargetView(target, new Color4(0, 0, 0, 1));
        var rect = Layout;
        context.RSSetViewport(new Viewport((float)rect.X, (float)rect.Y, (float)rect.Width, (float)rect.Height));
        context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        context.VSSetShader(vertex); context.PSSetShader(fullRange ? pixelFull : pixelLimited);
        context.PSSetSampler(0, sampler); context.PSSetShaderResource(0, yView!); context.PSSetShaderResource(1, uvView!);
        context.Draw(3, 0);
        long presentStarted = Stopwatch.GetTimestamp();
        if (log?.Enabled == true) log.Record("dxgi_present_begin");
        swap.Present(0, PresentFlags.None).CheckError();
        if (log?.Enabled == true) log.Record("dxgi_present_end", new { ms = Stopwatch.GetElapsedTime(presentStarted).TotalMilliseconds });
    }
    public void Dispose()
    {
        context.ClearState(); context.Flush();
        target?.Dispose(); yView?.Dispose(); uvView?.Dispose(); yTexture?.Dispose(); uvTexture?.Dispose();
        sampler.Dispose(); vertex.Dispose(); pixelLimited.Dispose(); pixelFull.Dispose(); swap.Dispose(); context.Dispose(); device.Dispose();
    }
}
