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

/// <summary>Os dois testes gráficos, no estilo do 3DMark: um puxa geometria, o outro cálculo de pixel.</summary>
public enum Render3DScene
{
    /// <summary>Teste gráfico 1: 131 mil cubos (1,6 milhão de triângulos) com 16 luzes e textura.</summary>
    Geometria = 1,
    /// <summary>Teste gráfico 2: túnel por ray marching com sombras suaves, oclusão de ambiente e reflexo.</summary>
    Sombreamento = 2,
    /// <summary>Tarefa leve: o túnel simples e poucos cubos, a 60 FPS travados (como vídeo ou interface).</summary>
    Leve = 3,
}

/// <summary>Uma leitura da placa NVIDIA (zeros quando não há NVIDIA).</summary>
public readonly record struct GpuReading(int Temp, double PowerW, int CoreMhz, int UtilPct)
{
    public static GpuReading Read(Nvml? nvml) => nvml is null ? default
        : new(nvml.Temperature() ?? 0, nvml.PowerW() ?? 0, nvml.ClockMhz() ?? 0, nvml.UtilizationPct() ?? 0);
}

/// <summary>Um segundo do teste: FPS daquele segundo e as leituras da placa.</summary>
public sealed record Render3DSecond(
    [property: System.Text.Json.Serialization.JsonPropertyName("s")] double Second,
    [property: System.Text.Json.Serialization.JsonPropertyName("fps")] double Fps,
    [property: System.Text.Json.Serialization.JsonPropertyName("gpu_c")] int Temp,
    [property: System.Text.Json.Serialization.JsonPropertyName("gpu_w")] double PowerW,
    [property: System.Text.Json.Serialization.JsonPropertyName("mhz")] int CoreMhz,
    [property: System.Text.Json.Serialization.JsonPropertyName("uso")] int UtilPct);

/// <summary>Resultado de uma rodada do teste 3D.</summary>
public sealed class Render3DResult
{
    public bool Ok { get; set; } = true;
    /// <summary>"", "artefato", "driver" ou "temperatura".</summary>
    public string Reason { get; set; } = "";
    public string Adapter { get; set; } = "";
    public Render3DScene Scene { get; set; }
    public int Frames { get; set; }
    public double AvgFps { get; set; }
    /// <summary>FPS dos 1% quadros mais lentos (o que se sente como engasgo).</summary>
    public double LowFps { get; set; }
    public int Checks { get; set; }
    public int Artifacts { get; set; }
    public int MaxGpuTemp { get; set; }
    public int MaxCoreMhz { get; set; }
    public int AvgCoreMhz { get; set; }
    public int AvgUtilPct { get; set; }
    public double AvgGpuW { get; set; }
    public List<Render3DSecond> Seconds { get; } = new();
    public string Detail { get; set; } = "";
}

/// <summary>
/// Teste 3D próprio em Direct3D 11, desenhando fora da tela (não abre janela nem disputa a tela
/// com nada), com dois testes gráficos no estilo do 3DMark (geometria e sombreamento) em 2560x1440.
/// Até três quadros ficam na fila da placa, como num jogo: assim o FPS mede a placa, não o tempo
/// de ida e volta entre CPU e placa. A cada 2 s um quadro fixo é desenhado de novo e comparado com
/// o desenhado no clock de fábrica: qualquer pixel diferente é um artefato, sinal de clock instável
/// que o teste de cálculo (CUDA) não pega, porque esta parte da placa (rasterizador, texturas,
/// escrita de pixels) é a que os jogos usam.
/// </summary>
public sealed class Render3D : IDisposable
{
    public const uint DefaultWidth = 2560, DefaultHeight = 1440;
    private const int InFlight = 3;
    private const float FixedTime = 3.7f;

    /// <summary>Carga de cada teste: passos do ray marching, cubos, luzes, sombra, oclusão e reflexo.</summary>
    private static (float Steps, uint Grid, uint Layers, float Lights, float Shadow, float Ao, float Refl) Load(Render3DScene scene) =>
        scene switch
        {
            Render3DScene.Geometria => (48f, 64u, 32u, 16f, 16f, 0f, 0f),
            Render3DScene.Sombreamento => (256f, 16u, 8u, 4f, 64f, 6f, 96f),
            _ => (16f, 8u, 2u, 2f, 0f, 0f, 0f),
        };

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _ctx;
    private readonly ID3D11Texture2D _target, _depth, _staging, _fence, _albedo;
    private readonly ID3D11Texture2D[] _fenceRing = new ID3D11Texture2D[InFlight];
    private readonly ID3D11RenderTargetView _rtv, _fenceRtv;
    private readonly ID3D11DepthStencilView _dsv;
    private readonly ID3D11ShaderResourceView _albedoView;
    private readonly ID3D11SamplerState _sampler;
    private readonly ID3D11RasterizerState _raster;
    private readonly ID3D11Buffer _frame;
    private readonly ID3D11VertexShader _vsFull, _vsCube;
    private readonly ID3D11PixelShader _psFull, _psCube;
    private readonly Dictionary<Render3DScene, string> _reference = new();
    public uint Width { get; }
    public uint Height { get; }
    public string AdapterName { get; }
    public bool IsNvidia { get; }
    public bool HasReference => _reference.Count == 2;

    private Render3D(IDXGIAdapter1? adapter, DriverType driver, string name, bool nvidia, uint width, uint height)
    {
        AdapterName = name;
        IsNvidia = nvidia;
        Width = width;
        Height = height;
        D3D11.D3D11CreateDevice(adapter, driver, DeviceCreationFlags.None,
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
        for (int i = 0; i < InFlight; i++) _fenceRing[i] = _device.CreateTexture2D(Staging(1, 1));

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
        _frame = _device.CreateBuffer(new BufferDescription(32, BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write));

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
    /// <summary>
    /// Abre na placa NVIDIA (ou na que houver). Com integrated, prefere a integrada: é onde o Windows
    /// desenha a área de trabalho, o navegador e o vídeo, com a dedicada parada (Optimus).
    /// </summary>
    public static Render3D? TryOpen(out string error, uint width = DefaultWidth, uint height = DefaultHeight, bool integrated = false)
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
                if (!software && (desc.VendorId == 0x10DE) != integrated && chosen is null) chosen = adapter;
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
            var r = new Render3D(use, DriverType.Unknown, name, use.Description1.VendorId == 0x10DE, width, height);
            use.Dispose();
            return r;
        }
        catch (Exception ex)                         // "Try": shader que não compila, driver ausente etc. viram mensagem
        {
            error = ex.Message;
            return null;
        }
    }

    /// <summary>Se o Windows enxerga uma placa NVIDIA agora (desligada no modo Eco, ela some da lista).</summary>
    public static bool NvidiaPresent()
    {
        try
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            for (uint i = 0; factory.EnumAdapters1(i, out IDXGIAdapter1 adapter).Success; i++)
            {
                using (adapter)
                    if (adapter.Description1.VendorId == 0x10DE) return true;
            }
        }
        catch (SharpGenException) { }
        return false;
    }

    /// <summary>A placa de vídeo feita em software do Windows (WARP): para os testes automáticos, sem placa.</summary>
    public static Render3D OpenSoftware(uint width, uint height) =>
        new(null, DriverType.Warp, "Microsoft WARP (software)", false, width, height);

    private void SetFrame(Render3DScene scene, float time)
    {
        var l = Load(scene);
        var mapped = _ctx.Map(_frame, 0, MapMode.WriteDiscard, MapFlags.None);
        Marshal.Copy(new[] { time, (float)Width / Height, l.Steps, l.Grid, l.Shadow, l.Lights, l.Ao, l.Refl }, 0, mapped.DataPointer, 8);
        _ctx.Unmap(_frame, 0);
    }

    /// <summary>Manda um quadro para a placa (não espera terminar).</summary>
    private void Submit(Render3DScene scene, float time)
    {
        var l = Load(scene);
        SetFrame(scene, time);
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

        // Cubos primeiro (de perto para longe: o teste de profundidade descarta o que fica atrás), fundo depois.
        _ctx.VSSetShader(_vsCube);
        _ctx.PSSetShader(_psCube);
        _ctx.DrawInstanced(36, l.Grid * l.Grid * l.Layers, 0, 0);
        _ctx.VSSetShader(_vsFull);
        _ctx.PSSetShader(_psFull);
        _ctx.Draw(3, 0);
    }

    /// <summary>
    /// Marca o fim do quadro: a placa executa em ordem, então quando a cópia do pixel-cerca para a
    /// posição <paramref name="slot"/> chega, o quadro acabou. Antes de reusar a posição, espera o
    /// quadro de três atrás: no máximo três quadros na fila.
    /// </summary>
    private void Fence(int slot, float time, bool waitOld)
    {
        if (waitOld) WaitSlot(slot);
        _ctx.OMSetRenderTargets(_fenceRtv);
        _ctx.ClearRenderTargetView(_fenceRtv, new Color4(time, 0, 0, 1));
        _ctx.CopyResource(_fenceRing[slot], _fence);
        _ctx.Flush();
    }

    private void WaitSlot(int slot)
    {
        _ctx.Map(_fenceRing[slot], 0, MapMode.Read, MapFlags.None);
        _ctx.Unmap(_fenceRing[slot], 0);
    }

    /// <summary>A imagem atual (BGRA, Width x Height). Espera a placa terminar tudo o que está na fila.</summary>
    /// <summary>A prévia da janela tem 1/4 da largura e da altura do quadro.</summary>
    public const int PreviewStep = 4;

    /// <summary>
    /// O quadro reduzido para a prévia da janela (pega 1 pixel a cada 4). A janela mostra a cena com
    /// 240 px de altura: mandar o quadro inteiro (2560×1440, 14,7 MB por segundo) travava a janela.
    /// </summary>
    public byte[] ReadPreview()
    {
        _ctx.CopyResource(_staging, _target);
        var mapped = _ctx.Map(_staging, 0, MapMode.Read, MapFlags.None);
        try
        {
            int w = (int)Width / PreviewStep, h = (int)Height / PreviewStep;
            var pixels = new byte[w * h * 4];
            var row = new byte[(int)Width * 4];
            for (int y = 0; y < h; y++)
            {
                Marshal.Copy(mapped.DataPointer + y * PreviewStep * (int)mapped.RowPitch, row, 0, row.Length);
                for (int x = 0; x < w; x++)
                    Buffer.BlockCopy(row, x * PreviewStep * 4, pixels, (y * w + x) * 4, 4);
            }
            return pixels;
        }
        finally
        {
            _ctx.Unmap(_staging, 0);
        }
    }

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

    private string FixedFrameHash(Render3DScene scene)
    {
        Submit(scene, FixedTime);
        return Convert.ToHexString(SHA256.HashData(ReadPixels()));
    }

    /// <summary>
    /// O quadro fixo de cada teste no clock atual (chame no clock de fábrica), duas vezes: as duas
    /// têm que bater.
    /// </summary>
    public void MakeReference()
    {
        foreach (var scene in new[] { Render3DScene.Geometria, Render3DScene.Sombreamento })
        {
            string a = FixedFrameHash(scene), b = FixedFrameHash(scene);
            if (a != b) throw new InvalidOperationException("A placa desenhou o mesmo quadro de dois jeitos mesmo no clock de fábrica.");
            _reference[scene] = a;
        }
    }

    /// <summary>
    /// Roda um teste gráfico. O primeiro <paramref name="skipSeconds"/> fica fora da conta (a fila
    /// enchendo e o clock subindo), como o 3DMark faz com o primeiro segundo. sample() lê a placa
    /// NVIDIA uma vez por segundo.
    /// </summary>
    public Render3DResult Run(Render3DScene scene, double seconds, Func<GpuReading> sample, int tempStopC,
                              Func<bool>? stop = null, Action<byte[]>? preview = null, double skipSeconds = 1.0)
    {
        if (!HasReference) throw new InvalidOperationException("Chame MakeReference() antes de Run().");
        var r = new Render3DResult { Adapter = AdapterName, Scene = scene };
        var frameMs = new List<double>();
        var powers = new List<double>();
        var clocks = new List<int>();
        var utils = new List<int>();
        var clock = Stopwatch.StartNew();
        double lastCheck = 0, lastSample = 0, lastPreview = -10, last = 0;
        int refill = InFlight;                   // quadros até a fila encher (no começo e depois de cada parada)
        int secondFrames = 0;
        double secondMs = 0;
        long frame = 0;
        try
        {
            while (clock.Elapsed.TotalSeconds < seconds && stop?.Invoke() != true)
            {
                float time = (float)(clock.Elapsed.TotalSeconds % 600);
                Submit(scene, time);
                Fence((int)(frame % InFlight), time, waitOld: frame >= InFlight);
                frame++;

                double now = clock.Elapsed.TotalSeconds;
                double dt = (now - last) * 1000;
                last = now;
                if (refill > 0) refill--;
                else if (now >= skipSeconds)
                {
                    frameMs.Add(dt);
                    secondFrames++;
                    secondMs += dt;
                }

                bool stalled = false;                // ler a imagem esvazia a fila: os próximos quadros não contam
                if (preview is not null && now - lastPreview >= 1.0)
                {
                    lastPreview = now;
                    preview(ReadPreview());
                    stalled = true;
                }
                if (now - lastCheck >= 2.0)
                {
                    lastCheck = now;
                    stalled = true;
                    r.Checks++;
                    if (FixedFrameHash(scene) != _reference[scene])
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
                    var g = sample();
                    r.MaxGpuTemp = Math.Max(r.MaxGpuTemp, g.Temp);
                    r.MaxCoreMhz = Math.Max(r.MaxCoreMhz, g.CoreMhz);
                    if (now >= skipSeconds)
                    {
                        if (g.PowerW > 0) powers.Add(g.PowerW);
                        if (g.CoreMhz > 0) clocks.Add(g.CoreMhz);
                        if (g.UtilPct > 0) utils.Add(g.UtilPct);
                        r.Seconds.Add(new Render3DSecond(Math.Round(now, 1),
                            secondMs > 0 ? Math.Round(secondFrames * 1000 / secondMs, 1) : 0, g.Temp, Math.Round(g.PowerW, 1), g.CoreMhz, g.UtilPct));
                    }
                    secondFrames = 0;
                    secondMs = 0;
                    if (g.Temp >= tempStopC)
                    {
                        r.Ok = false;
                        r.Reason = "temperatura";
                        r.Detail = $"A placa chegou a {g.Temp} °C (limite {tempStopC} °C).";
                        break;
                    }
                }
                if (stalled)
                {
                    refill = InFlight;
                    last = clock.Elapsed.TotalSeconds;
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
        r.AvgCoreMhz = clocks.Count > 0 ? (int)clocks.Average() : 0;
        r.AvgUtilPct = utils.Count > 0 ? (int)utils.Average() : 0;
        return r;
    }

    /// <summary>
    /// Desenha em ritmo fixo (por exemplo 60 FPS), esperando cada quadro terminar: mede quantos
    /// quadros ficaram prontos dentro do tempo de um quadro. É a carga leve e constante de vídeo,
    /// interface e navegador, para comparar quanto cada perfil gasta fazendo o mesmo trabalho.
    /// </summary>
    public (int Frames, double OnTimePct, double AvgMs) RunPaced(Render3DScene scene, double seconds, double fps,
                                                                Func<bool>? stop = null, double skipSeconds = 2)
    {
        double budget = 1000.0 / fps;
        int frames = 0, onTime = 0;
        double sum = 0, next = 0;
        var clock = Stopwatch.StartNew();
        using var timer = PreciseTimer.Create();
        while (clock.Elapsed.TotalSeconds < seconds && stop?.Invoke() != true)
        {
            double start = clock.Elapsed.TotalMilliseconds;
            float time = (float)(start / 1000 % 600);
            Submit(scene, time);
            Fence(0, time, waitOld: false);
            WaitSlot(0);
            double end = clock.Elapsed.TotalMilliseconds, took = end - start;
            if (start / 1000 >= skipSeconds)
            {
                frames++;
                sum += took;
                if (took <= budget) onTime++;
            }
            next += budget;
            if (next < end) next = end;              // atrasou: não tenta compensar desenhando correndo
            timer.Wait(next - clock.Elapsed.TotalMilliseconds);
        }
        return (frames, frames > 0 ? Math.Round(100.0 * onTime / frames, 1) : 0, frames > 0 ? Math.Round(sum / frames, 2) : 0);
    }

    public void Dispose()
    {
        foreach (IDisposable d in new IDisposable[]
                 {
                     _psCube, _vsCube, _psFull, _vsFull, _frame, _raster, _sampler, _albedoView, _albedo,
                     _fenceRtv, _fence, _staging, _dsv, _depth, _rtv, _target,
                 })
            d.Dispose();
        foreach (var f in _fenceRing) f.Dispose();
        _ctx.Dispose();
        _device.Dispose();
    }
}

/// <summary>Espera de alta resolução do Windows (o Thread.Sleep comum só acorda a cada ~15 ms).</summary>
internal sealed class PreciseTimer : IDisposable
{
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint access);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimer(IntPtr timer, ref long dueTime, int period, IntPtr completion, IntPtr arg,
                                                [MarshalAs(UnmanagedType.Bool)] bool resume);
    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    private const uint HighResolution = 0x2, AllAccess = 0x1F0003;
    private IntPtr _handle;

    public static PreciseTimer Create() => new() { _handle = CreateWaitableTimerExW(IntPtr.Zero, null, HighResolution, AllAccess) };

    public void Wait(double ms)
    {
        if (ms <= 0) return;
        long due = -(long)(ms * 10_000);              // negativo = relativo, em unidades de 100 ns
        if (_handle != IntPtr.Zero && SetWaitableTimer(_handle, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
            WaitForSingleObject(_handle, 1000);
        else
            System.Threading.Thread.Sleep((int)Math.Ceiling(ms));
    }

    public void Dispose()
    {
        if (_handle != IntPtr.Zero) CloseHandle(_handle);
        _handle = IntPtr.Zero;
    }
}
