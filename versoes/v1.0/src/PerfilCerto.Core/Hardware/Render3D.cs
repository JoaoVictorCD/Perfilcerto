using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using SharpGen.Runtime;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using MapFlags = Vortice.Direct3D11.MapFlags;

namespace PerfilCerto.Hardware;

/// <summary>Resultado de uma rodada do teste 3D.</summary>
public sealed class Render3DResult
{
    public bool Ok { get; set; } = true;
    /// <summary>"", "artefato", "driver" ou "temperatura".</summary>
    public string Reason { get; set; } = "";
    public string Adapter { get; set; } = "";
    public int Frames { get; set; }
    public double AvgFps { get; set; }
    /// <summary>FPS dos 1% quadros mais lentos (o que se sente como engasgo).</summary>
    public double LowFps { get; set; }
    public int Checks { get; set; }
    public int Artifacts { get; set; }
    public int MaxGpuTemp { get; set; }
    public int MaxCoreMhz { get; set; }
    public double AvgGpuW { get; set; }
    public string Detail { get; set; } = "";
}

/// <summary>
/// Teste 3D próprio em Direct3D 11, desenhando fora da tela (não abre janela nem disputa a tela
/// com nada). Mede FPS médio e dos 1% quadros mais lentos e, a cada 2 s, desenha de novo um quadro
/// fixo e compara com o desenhado no clock de fábrica: qualquer pixel diferente é um artefato,
/// sinal de clock instável que o teste de cálculo (CUDA) não pega, porque esta parte da placa
/// (rasterizador, texturas, escrita de pixels) é a que os jogos usam.
/// </summary>
public sealed class Render3D : IDisposable
{
    public const uint Width = 1920, Height = 1080;
    private const uint Grid = 32, Layers = 24, Steps = 96;
    private const float FixedTime = 3.7f;

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _ctx;
    private readonly ID3D11Texture2D _target, _depth, _staging, _fence, _fenceStaging, _albedo;
    private readonly ID3D11RenderTargetView _rtv, _fenceRtv;
    private readonly ID3D11DepthStencilView _dsv;
    private readonly ID3D11ShaderResourceView _albedoView;
    private readonly ID3D11SamplerState _sampler;
    private readonly ID3D11RasterizerState _raster;
    private readonly ID3D11Buffer _frame;
    private readonly ID3D11VertexShader _vsFull, _vsCube;
    private readonly ID3D11PixelShader _psFull, _psCube;
    public string AdapterName { get; }
    public bool IsNvidia { get; }
    public string? Reference { get; private set; }

    private Render3D(IDXGIAdapter1? adapter, string name, bool nvidia)
    {
        AdapterName = name;
        IsNvidia = nvidia;
        D3D11.D3D11CreateDevice(adapter, adapter is null ? DriverType.Hardware : DriverType.Unknown, DeviceCreationFlags.None,
                                new[] { FeatureLevel.Level_11_0 }, out ID3D11Device device, out ID3D11DeviceContext context).CheckError();
        _device = device;
        _ctx = context;

        _target = _device.CreateTexture2D(Tex(Width, Height, Format.B8G8R8A8_UNorm, BindFlags.RenderTarget));
        _rtv = _device.CreateRenderTargetView(_target);
        _depth = _device.CreateTexture2D(Tex(Width, Height, Format.D32_Float, BindFlags.DepthStencil));
        _dsv = _device.CreateDepthStencilView(_depth);
        _staging = _device.CreateTexture2D(Staging(Width, Height));
        _fence = _device.CreateTexture2D(Tex(1, 1, Format.B8G8R8A8_UNorm, BindFlags.RenderTarget));
        _fenceRtv = _device.CreateRenderTargetView(_fence);
        _fenceStaging = _device.CreateTexture2D(Staging(1, 1));

        // Textura de 1024x1024 gerada aqui (ruído fixo): pesa nas unidades de textura.
        const int size = 1024;
        var pixels = new byte[size * size * 4];
        uint x = 2463534242;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            x ^= x << 13; x ^= x >> 17; x ^= x << 5;
            byte v = (byte)(96 + (x & 127));
            pixels[i] = v; pixels[i + 1] = (byte)(v * 0.8); pixels[i + 2] = (byte)(255 - v / 2); pixels[i + 3] = 255;
        }
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            _albedo = _device.CreateTexture2D(Tex(size, size, Format.B8G8R8A8_UNorm, BindFlags.ShaderResource),
                                              new[] { new SubresourceData(handle.AddrOfPinnedObject(), size * 4) });
        }
        finally
        {
            handle.Free();
        }
        _albedoView = _device.CreateShaderResourceView(_albedo);
        _sampler = _device.CreateSamplerState(SamplerDescription.LinearWrap);
        _raster = _device.CreateRasterizerState(RasterizerDescription.CullNone);
        _frame = _device.CreateBuffer(new BufferDescription(16, BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write));

        _vsFull = _device.CreateVertexShader(Compile("VSFull", "vs_5_0").Span);
        _psFull = _device.CreatePixelShader(Compile("PSFull", "ps_5_0").Span);
        _vsCube = _device.CreateVertexShader(Compile("VSCube", "vs_5_0").Span);
        _psCube = _device.CreatePixelShader(Compile("PSCube", "ps_5_0").Span);
    }

    private static ReadOnlyMemory<byte> Compile(string entry, string profile) =>
        Compiler.Compile(Render3DShaders.Source, entry, "perfilcerto3d.hlsl", profile);

    private static Texture2DDescription Tex(uint w, uint h, Format format, BindFlags bind) => new()
    {
        Width = w, Height = h, MipLevels = 1, ArraySize = 1, Format = format,
        SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = bind,
    };

    private static Texture2DDescription Staging(uint w, uint h) => new()
    {
        Width = w, Height = h, MipLevels = 1, ArraySize = 1, Format = Format.B8G8R8A8_UNorm,
        SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging, CPUAccessFlags = CpuAccessFlags.Read,
    };

    /// <summary>Abre na placa NVIDIA; sem ela (modo Eco), na placa que estiver ligada.</summary>
    public static Render3D? TryOpen(out string error)
    {
        error = "";
        try
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            IDXGIAdapter1? chosen = null, fallback = null;
            for (uint i = 0; factory.EnumAdapters1(i, out IDXGIAdapter1 adapter).Success; i++)
            {
                var desc = adapter.Description1;
                bool software = (desc.Flags & AdapterFlags.Software) != 0;
                if (!software && desc.VendorId == 0x10DE && chosen is null) chosen = adapter;
                else if (!software && fallback is null) fallback = adapter;
                else adapter.Dispose();
            }
            var use = chosen ?? fallback;
            if (use is null)
            {
                error = "Nenhuma placa de vídeo com Direct3D 11.";
                return null;
            }
            if (chosen is not null) fallback?.Dispose();
            string name = use.Description1.Description.Trim();
            var r = new Render3D(use, name, chosen is not null);
            use.Dispose();
            return r;
        }
        catch (Exception ex)                         // "Try": shader que não compila, driver ausente etc. viram mensagem
        {
            error = ex.Message;
            return null;
        }
    }

    private void SetFrame(float time)
    {
        var mapped = _ctx.Map(_frame, 0, MapMode.WriteDiscard, MapFlags.None);
        Marshal.Copy(new[] { time, (float)Width / Height, (float)Steps, (float)Grid }, 0, mapped.DataPointer, 4);
        _ctx.Unmap(_frame, 0);
    }

    /// <summary>Desenha um quadro e espera a placa terminar.</summary>
    private void Draw(float time)
    {
        SetFrame(time);
        _ctx.OMSetRenderTargets(_rtv, _dsv);
        _ctx.RSSetViewport(0, 0, Width, Height);
        _ctx.RSSetState(_raster);
        _ctx.ClearRenderTargetView(_rtv, new Color4(0, 0, 0, 1));
        _ctx.ClearDepthStencilView(_dsv, DepthStencilClearFlags.Depth, 1.0f, 0);
        _ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _ctx.VSSetConstantBuffer(0, _frame);
        _ctx.PSSetConstantBuffer(0, _frame);
        _ctx.PSSetShaderResource(0, _albedoView);
        _ctx.PSSetSampler(0, _sampler);

        _ctx.VSSetShader(_vsCube);
        _ctx.PSSetShader(_psCube);
        _ctx.DrawInstanced(36, Grid * Grid * Layers, 0, 0);
        _ctx.VSSetShader(_vsFull);
        _ctx.PSSetShader(_psFull);
        _ctx.Draw(3, 0);

        // A placa executa em ordem: quando a cópia do pixel-cerca chega, o quadro acabou.
        _ctx.OMSetRenderTargets(_fenceRtv);
        _ctx.ClearRenderTargetView(_fenceRtv, new Color4(time, 0, 0, 1));
        _ctx.CopyResource(_fenceStaging, _fence);
        _ctx.Map(_fenceStaging, 0, MapMode.Read, MapFlags.None);
        _ctx.Unmap(_fenceStaging, 0);
    }

    /// <summary>A imagem atual (BGRA, Width x Height).</summary>
    public byte[] ReadPixels()
    {
        _ctx.CopyResource(_staging, _target);
        var mapped = _ctx.Map(_staging, 0, MapMode.Read, MapFlags.None);
        try
        {
            int row = (int)Width * 4;
            var pixels = new byte[row * (int)Height];
            for (int y = 0; y < Height; y++)
                Marshal.Copy(mapped.DataPointer + y * (int)mapped.RowPitch, pixels, y * row, row);
            return pixels;
        }
        finally
        {
            _ctx.Unmap(_staging, 0);
        }
    }

    private string FixedFrameHash()
    {
        Draw(FixedTime);
        return Convert.ToHexString(SHA256.HashData(ReadPixels()));
    }

    /// <summary>O quadro fixo no clock atual (chame no clock de fábrica), duas vezes: as duas têm que bater.</summary>
    public void MakeReference()
    {
        string a = FixedFrameHash(), b = FixedFrameHash();
        if (a != b) throw new InvalidOperationException("A placa desenhou o mesmo quadro de dois jeitos mesmo no clock de fábrica.");
        Reference = a;
    }

    /// <summary>Roda o teste. sample() devolve (temperatura, consumo, clock) da placa NVIDIA, ou zeros.</summary>
    public Render3DResult Run(double seconds, Func<(int Temp, double PowerW, int CoreMhz)> sample, int tempStopC,
                              Func<bool>? stop = null, Action<byte[]>? preview = null)
    {
        if (Reference is null) throw new InvalidOperationException("Chame MakeReference() antes de Run().");
        var r = new Render3DResult { Adapter = AdapterName };
        var frameMs = new List<double>();
        var powers = new List<double>();
        var clock = Stopwatch.StartNew();
        double lastCheck = 0, lastSample = -1, lastPreview = -10;
        try
        {
            while (clock.Elapsed.TotalSeconds < seconds && stop?.Invoke() != true)
            {
                double t0 = clock.Elapsed.TotalMilliseconds;
                Draw((float)(clock.Elapsed.TotalSeconds % 600));
                frameMs.Add(clock.Elapsed.TotalMilliseconds - t0);

                double now = clock.Elapsed.TotalSeconds;
                if (preview is not null && now - lastPreview >= 1.0)
                {
                    lastPreview = now;
                    preview(ReadPixels());
                }
                if (now - lastCheck >= 2.0)
                {
                    lastCheck = now;
                    r.Checks++;
                    if (FixedFrameHash() != Reference)
                    {
                        r.Artifacts++;
                        r.Ok = false;
                        r.Reason = "artefato";
                        r.Detail = "Um quadro saiu diferente do desenhado no clock de fábrica (artefato).";
                        break;
                    }
                }
                if (now - lastSample >= 1.0)
                {
                    lastSample = now;
                    var (temp, power, core) = sample();
                    if (now > 3) powers.Add(power);
                    r.MaxGpuTemp = Math.Max(r.MaxGpuTemp, temp);
                    r.MaxCoreMhz = Math.Max(r.MaxCoreMhz, core);
                    if (temp >= tempStopC)
                    {
                        r.Ok = false;
                        r.Reason = "temperatura";
                        r.Detail = $"A placa chegou a {temp} °C (limite {tempStopC} °C).";
                        break;
                    }
                }
            }
        }
        catch (SharpGenException ex)
        {
            r.Ok = false;
            r.Reason = "driver";
            r.Detail = $"O driver de vídeo parou de responder ({ex.ResultCode}).";
        }
        r.Frames = frameMs.Count;
        double total = frameMs.Sum() / 1000.0;
        r.AvgFps = total > 0 ? Math.Round(r.Frames / total, 1) : 0;
        if (frameMs.Count > 0)
        {
            var sorted = frameMs.OrderByDescending(x => x).ToList();
            int n = Math.Max(1, sorted.Count / 100);
            r.LowFps = Math.Round(1000.0 / sorted.Take(n).Average(), 1);
        }
        r.AvgGpuW = powers.Count > 0 ? Math.Round(powers.Average(), 1) : 0;
        return r;
    }

    public void Dispose()
    {
        foreach (IDisposable d in new IDisposable[]
                 {
                     _psCube, _vsCube, _psFull, _vsFull, _frame, _raster, _sampler, _albedoView, _albedo,
                     _fenceRtv, _fence, _fenceStaging, _staging, _dsv, _depth, _rtv, _target, _ctx, _device,
                 })
            d.Dispose();
    }
}
