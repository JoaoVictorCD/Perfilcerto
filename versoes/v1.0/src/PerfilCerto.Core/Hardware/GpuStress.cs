using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace PerfilCerto.Hardware;

public sealed class CudaException : Exception
{
    public int Code { get; }
    public CudaException(string function, int code) : base($"{function} falhou com código CUDA {code}") => Code = code;
}

/// <summary>Resultado de uma rodada do estresse da GPU.</summary>
public sealed class StressResult
{
    public bool Ok { get; set; } = true;
    /// <summary>"", "erro-calculo", "erro-memoria", "driver", "temperatura" ou "banda".</summary>
    public string Reason { get; set; } = "";
    public int AluRuns { get; set; }
    public long MemErrors { get; set; }
    public double? BandwidthGbps { get; set; }
    public int MaxGpuTemp { get; set; }
    public double MaxPowerW { get; set; }
    public int MaxCoreMhz { get; set; }
    /// <summary>Rodadas de cálculo por segundo (o desempenho).</summary>
    public double AluRate { get; set; }
    /// <summary>Consumo médio da GPU durante o teste (sem os 3 s iniciais).</summary>
    public double AvgPowerW { get; set; }
    public List<string> Details { get; } = new();
}

/// <summary>
/// Teste de estresse da GPU pela API de driver do CUDA (nvcuda.dll, que vem com o driver
/// da NVIDIA: não precisa do CUDA Toolkit). Os kernels são os mesmos da versão Python,
/// em PTX, compilados pelo driver para a placa instalada.
///   alu_stress: contas em ponto flutuante (FMA) + hash inteiro. O resultado precisa ser
///               IDÊNTICO toda vez; um bit diferente = clock alto demais.
///   mem_write / mem_verify: escreve um padrão em 60% da memória livre (até FullMemBytes), confere
///               e mede a banda (memória instável corrige erros sozinha e fica lenta).
/// Cada lançamento dura ~120 ms, longe dos ~2 s em que o Windows reinicia o driver (TDR).
/// </summary>
public sealed class GpuStress : IDisposable
{
    public const string Ptx = """
    .version 7.0
    .target sm_52
    .address_size 64

    .visible .entry alu_stress(
        .param .u64 p_out,
        .param .u32 p_iters
    )
    {
        .reg .pred  %p<2>;
        .reg .b32   %r<12>;
        .reg .f32   %f<8>;
        .reg .b64   %rd<4>;

        ld.param.u64    %rd1, [p_out];
        ld.param.u32    %r1, [p_iters];
        mov.u32         %r2, %ctaid.x;
        mov.u32         %r3, %ntid.x;
        mov.u32         %r4, %tid.x;
        mad.lo.s32      %r5, %r2, %r3, %r4;
        mul.lo.u32      %r6, %r5, 0x9E3779B1;
        add.u32         %r6, %r6, 1;
        and.b32         %r7, %r5, 1023;
        cvt.rn.f32.u32  %f1, %r7;
        fma.rn.f32      %f1, %f1, 0f3A83126F, 0f3F800000;
        add.f32         %f2, %f1, 0f3F000000;
        add.f32         %f3, %f1, 0f40000000;
        add.f32         %f4, %f1, 0f40400000;
        mov.u32         %r8, 0;
    $L_alu_loop:
        setp.ge.u32     %p1, %r8, %r1;
        @%p1 bra        $L_alu_done;
        fma.rn.f32      %f1, %f1, 0f3F7FBE77, 0f3C23D70A;
        fma.rn.f32      %f2, %f2, 0f3F7FBE77, 0f3C23D70A;
        fma.rn.f32      %f3, %f3, 0f3F7FBE77, 0f3C23D70A;
        fma.rn.f32      %f4, %f4, 0f3F7FBE77, 0f3C23D70A;
        fma.rn.f32      %f1, %f1, 0f3F7FBE77, 0f3C23D70A;
        fma.rn.f32      %f2, %f2, 0f3F7FBE77, 0f3C23D70A;
        fma.rn.f32      %f3, %f3, 0f3F7FBE77, 0f3C23D70A;
        fma.rn.f32      %f4, %f4, 0f3F7FBE77, 0f3C23D70A;
        mad.lo.u32      %r6, %r6, 1664525, 1013904223;
        shr.u32         %r9, %r6, 13;
        xor.b32         %r6, %r6, %r9;
        add.u32         %r8, %r8, 1;
        bra.uni         $L_alu_loop;
    $L_alu_done:
        add.f32         %f5, %f1, %f2;
        add.f32         %f6, %f3, %f4;
        add.f32         %f7, %f5, %f6;
        mov.b32         %r10, %f7;
        xor.b32         %r11, %r6, %r10;
        mul.wide.u32    %rd2, %r5, 4;
        add.s64         %rd3, %rd1, %rd2;
        st.global.u32   [%rd3], %r11;
        ret;
    }

    .visible .entry mem_write(
        .param .u64 p_buf,
        .param .u32 p_n,
        .param .u32 p_seed
    )
    {
        .reg .pred  %p<2>;
        .reg .b32   %r<12>;
        .reg .b64   %rd<4>;

        ld.param.u64    %rd1, [p_buf];
        ld.param.u32    %r1, [p_n];
        ld.param.u32    %r2, [p_seed];
        mov.u32         %r3, %ctaid.x;
        mov.u32         %r4, %ntid.x;
        mov.u32         %r5, %tid.x;
        mad.lo.s32      %r6, %r3, %r4, %r5;
        mov.u32         %r7, %nctaid.x;
        mul.lo.u32      %r7, %r7, %r4;
    $L_w_loop:
        setp.ge.u32     %p1, %r6, %r1;
        @%p1 bra        $L_w_done;
        xor.b32         %r8, %r6, %r2;
        mul.lo.u32      %r8, %r8, 0x9E3779B1;
        shr.u32         %r9, %r8, 15;
        xor.b32         %r8, %r8, %r9;
        mul.wide.u32    %rd2, %r6, 4;
        add.s64         %rd3, %rd1, %rd2;
        st.global.u32   [%rd3], %r8;
        add.u32         %r6, %r6, %r7;
        bra.uni         $L_w_loop;
    $L_w_done:
        ret;
    }

    .visible .entry mem_verify(
        .param .u64 p_buf,
        .param .u32 p_n,
        .param .u32 p_seed,
        .param .u64 p_err
    )
    {
        .reg .pred  %p<3>;
        .reg .b32   %r<14>;
        .reg .b64   %rd<5>;

        ld.param.u64    %rd1, [p_buf];
        ld.param.u32    %r1, [p_n];
        ld.param.u32    %r2, [p_seed];
        ld.param.u64    %rd4, [p_err];
        mov.u32         %r3, %ctaid.x;
        mov.u32         %r4, %ntid.x;
        mov.u32         %r5, %tid.x;
        mad.lo.s32      %r6, %r3, %r4, %r5;
        mov.u32         %r7, %nctaid.x;
        mul.lo.u32      %r7, %r7, %r4;
    $L_v_loop:
        setp.ge.u32     %p1, %r6, %r1;
        @%p1 bra        $L_v_done;
        xor.b32         %r8, %r6, %r2;
        mul.lo.u32      %r8, %r8, 0x9E3779B1;
        shr.u32         %r9, %r8, 15;
        xor.b32         %r8, %r8, %r9;
        mul.wide.u32    %rd2, %r6, 4;
        add.s64         %rd3, %rd1, %rd2;
        ld.global.u32   %r10, [%rd3];
        setp.ne.u32     %p2, %r10, %r8;
        @%p2 atom.global.add.u32 %r11, [%rd4], 1;
        add.u32         %r6, %r6, %r7;
        bra.uni         $L_v_loop;
    $L_v_done:
        ret;
    }
    """;

    private const int AluBlocks = 2048, AluThreads = 256, MemBlocks = 1024, MemThreads = 256;

    private IntPtr _ctx, _mod, _alu, _mw, _mv;
    private ulong _out, _buf, _err;
    public uint AluIters { get; private set; } = 2000;
    public string? Reference { get; private set; }
    public uint MemElems { get; private set; }
    public Func<bool>? StopCheck { get; set; }

    /// <summary>Para validar ajustes (Otimizar): o máximo que se confere, e cabe em índice de 32 bits.</summary>
    public const ulong FullMemBytes = 2UL * 1024 * 1024 * 1024;

    /// <summary>Para um teste rápido (Diagnóstico). O Windows desconta a memória da placa também do limite de memória
    /// do PC: com os 2 GiB, a folga caiu de 1.529 para 276 MB (medido em 26/12/2026).</summary>
    public const ulong QuickMemBytes = 512UL * 1024 * 1024;

    private readonly ulong _maxMemBytes;

    public GpuStress(ulong maxMemBytes = FullMemBytes)
    {
        _maxMemBytes = maxMemBytes;
        Open();
    }

    /// <summary>Quanta memória da placa testar: 60% da livre, até o máximo, em múltiplos de 4 bytes.</summary>
    public static ulong MemBytes(ulong free, ulong max) => Math.Min((ulong)(free * 0.6), max) / 4 * 4;

    private static void Call(string name, int code)
    {
        if (code != 0) throw new CudaException(name, code);
    }

    /// <summary>Se algo falhar no meio, solta o que já abriu: quem chama não recebe o objeto para soltar, e cada
    /// falha prendia uns 170 MB até o programa fechar (medido em 27/12/2026).</summary>
    private void Open()
    {
        try { OpenContext(); }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void OpenContext()
    {
        Call("cuInit", Native.cuInit(0));
        Call("cuDeviceGet", Native.cuDeviceGet(out int dev, 0));
        Call("cuCtxCreate_v2", Native.cuCtxCreate_v2(out _ctx, 0, dev));
        byte[] image = Encoding.ASCII.GetBytes(Ptx.Replace("\r\n", "\n") + "\0");
        Call("cuModuleLoadData", Native.cuModuleLoadData(out _mod, image));
        Call("cuModuleGetFunction", Native.cuModuleGetFunction(out _alu, _mod, "alu_stress"));
        Call("cuModuleGetFunction", Native.cuModuleGetFunction(out _mw, _mod, "mem_write"));
        Call("cuModuleGetFunction", Native.cuModuleGetFunction(out _mv, _mod, "mem_verify"));
        Call("cuMemAlloc_v2", Native.cuMemAlloc_v2(out _out, (nuint)(AluBlocks * AluThreads * 4)));
        Call("cuMemAlloc_v2", Native.cuMemAlloc_v2(out _err, 4));
        Call("cuMemGetInfo_v2", Native.cuMemGetInfo_v2(out nuint free, out _));
        ulong memBytes = MemBytes(free, _maxMemBytes);
        MemElems = (uint)(memBytes / 4);
        Call("cuMemAlloc_v2", Native.cuMemAlloc_v2(out _buf, (nuint)memBytes));
    }

    public void Dispose()
    {
        if (_ctx != IntPtr.Zero)
        {
            try { Native.cuCtxDestroy_v2(_ctx); } catch (Exception) { }
            _ctx = IntPtr.Zero;
        }
    }

    /// <summary>Depois de uma queda do driver o contexto fica inválido: recria (a referência continua valendo).</summary>
    public void Reopen()
    {
        Dispose();
        System.Threading.Thread.Sleep(5000);      // o Windows leva alguns segundos para recuperar o driver
        Open();
    }

    private void Current() => Call("cuCtxSetCurrent", Native.cuCtxSetCurrent(_ctx));

    private void Launch(IntPtr func, uint blocks, uint threads, params object[] args)
    {
        var mem = Marshal.AllocHGlobal(8 * args.Length);
        try
        {
            var ptrs = new IntPtr[args.Length];
            for (int i = 0; i < args.Length; i++)
            {
                ptrs[i] = mem + 8 * i;
                if (args[i] is ulong u64) Marshal.WriteInt64(ptrs[i], unchecked((long)u64));
                else Marshal.WriteInt32(ptrs[i], unchecked((int)(uint)args[i]));
            }
            Call("cuLaunchKernel", Native.cuLaunchKernel(func, blocks, 1, 1, threads, 1, 1, 0, IntPtr.Zero, ptrs, IntPtr.Zero));
            Call("cuCtxSynchronize", Native.cuCtxSynchronize());
        }
        finally
        {
            Marshal.FreeHGlobal(mem);
        }
    }

    private string RunAlu()
    {
        Launch(_alu, AluBlocks, AluThreads, _out, AluIters);
        var host = new byte[AluBlocks * AluThreads * 4];
        Call("cuMemcpyDtoH_v2", Native.cuMemcpyDtoH_v2(host, _out, (nuint)host.Length));
        return Convert.ToHexString(SHA256.HashData(host));
    }

    private (uint Errors, double Gbps) RunMem(uint seed)
    {
        Call("cuMemsetD32_v2", Native.cuMemsetD32_v2(_err, 0, 1));
        var sw = Stopwatch.StartNew();
        Launch(_mw, MemBlocks, MemThreads, _buf, MemElems, seed);
        Launch(_mv, MemBlocks, MemThreads, _buf, MemElems, seed, _err);
        double dt = sw.Elapsed.TotalSeconds;
        var errs = new byte[4];
        Call("cuMemcpyDtoH_v2", Native.cuMemcpyDtoH_v2(errs, _err, 4));
        double moved = MemElems * 4.0 * 2;                 // escrita + leitura
        return (BitConverter.ToUInt32(errs), moved / dt / 1e9);
    }

    /// <summary>Ajusta o tamanho do kernel para ~120 ms por lançamento.</summary>
    public void Calibrate(double targetMs = 120)
    {
        Current();
        AluIters = 500;
        for (int i = 0; i < 6; i++)
        {
            var sw = Stopwatch.StartNew();
            RunAlu();
            double ms = sw.Elapsed.TotalMilliseconds;
            if (ms <= 0) break;
            double scale = targetMs / ms;
            AluIters = (uint)Math.Max(100, Math.Min(AluIters * scale, 2_000_000));
            if (scale > 0.8 && scale < 1.25) break;
        }
    }

    /// <summary>O cálculo no clock de fábrica, duas vezes: as duas têm que bater.</summary>
    public void MakeReference()
    {
        Current();
        string a = RunAlu(), b = RunAlu();
        if (a != b) throw new InvalidOperationException("A GPU deu resultados diferentes mesmo no clock de fábrica.");
        Reference = a;
    }

    /// <summary>Roda o estresse. sample() devolve (temperatura, consumo, clock do núcleo) da NVML.</summary>
    public StressResult Run(double seconds, Func<(int Temp, double PowerW, int CoreMhz)> sample, int tempStopC)
    {
        if (Reference is null) throw new InvalidOperationException("Chame MakeReference() antes de Run().");
        var r = new StressResult();
        var bands = new List<double>();
        var powers = new List<double>();
        var clock = Stopwatch.StartNew();
        double lastSample = -10;
        uint seed = 1;
        try
        {
            Current();
            while (clock.Elapsed.TotalSeconds < seconds)
            {
                if (StopCheck?.Invoke() == true) break;
                for (int i = 0; i < 8; i++)
                {
                    if (RunAlu() != Reference)
                    {
                        r.Ok = false; r.Reason = "erro-calculo";
                        r.Details.Add("Resultado de cálculo diferente da referência.");
                        return Finish(r, bands, powers, clock);
                    }
                    r.AluRuns++;
                }
                var (errors, gbps) = RunMem(seed++);
                bands.Add(gbps);
                if (errors > 0)
                {
                    r.Ok = false; r.Reason = "erro-memoria"; r.MemErrors = errors;
                    r.Details.Add($"{errors} erros de memória detectados.");
                    return Finish(r, bands, powers, clock);
                }
                if (clock.Elapsed.TotalSeconds - lastSample >= 1.0)
                {
                    lastSample = clock.Elapsed.TotalSeconds;
                    var (temp, power, core) = sample();
                    if (clock.Elapsed.TotalSeconds > 3) powers.Add(power);   // ignora o início, enquanto o clock sobe
                    r.MaxGpuTemp = Math.Max(r.MaxGpuTemp, temp);
                    r.MaxPowerW = Math.Max(r.MaxPowerW, power);
                    r.MaxCoreMhz = Math.Max(r.MaxCoreMhz, core);
                    if (temp >= tempStopC)
                    {
                        r.Ok = false; r.Reason = "temperatura";
                        r.Details.Add($"GPU chegou a {temp} °C (limite {tempStopC} °C).");
                        return Finish(r, bands, powers, clock);
                    }
                }
            }
        }
        catch (CudaException ex)
        {
            r.Ok = false; r.Reason = "driver";
            r.Details.Add(ex.Message);
        }
        return Finish(r, bands, powers, clock);
    }

    private static StressResult Finish(StressResult r, List<double> bands, List<double> powers, Stopwatch clock)
    {
        if (bands.Count > 0) r.BandwidthGbps = Median(bands);
        if (powers.Count > 0) r.AvgPowerW = Math.Round(powers.Average(), 1);
        double elapsed = clock.Elapsed.TotalSeconds;
        if (elapsed > 0) r.AluRate = Math.Round(r.AluRuns / elapsed, 3);
        return r;
    }

    public static double Median(List<double> values)
    {
        var s = values.OrderBy(v => v).ToList();
        int n = s.Count;
        return n % 2 == 1 ? s[n / 2] : (s[n / 2 - 1] + s[n / 2]) / 2;
    }

    private static class Native
    {
        private const string Dll = "nvcuda.dll";
        [DllImport(Dll)] public static extern int cuInit(uint flags);
        [DllImport(Dll)] public static extern int cuDeviceGet(out int device, int ordinal);
        [DllImport(Dll)] public static extern int cuCtxCreate_v2(out IntPtr ctx, uint flags, int dev);
        [DllImport(Dll)] public static extern int cuCtxDestroy_v2(IntPtr ctx);
        [DllImport(Dll)] public static extern int cuCtxSetCurrent(IntPtr ctx);
        [DllImport(Dll)] public static extern int cuCtxSynchronize();
        [DllImport(Dll)] public static extern int cuModuleLoadData(out IntPtr module, byte[] image);
        [DllImport(Dll, CharSet = CharSet.Ansi, BestFitMapping = false)]
        public static extern int cuModuleGetFunction(out IntPtr func, IntPtr module, string name);
        [DllImport(Dll)] public static extern int cuMemAlloc_v2(out ulong dptr, nuint bytes);
        [DllImport(Dll)] public static extern int cuMemGetInfo_v2(out nuint free, out nuint total);
        [DllImport(Dll)] public static extern int cuMemcpyDtoH_v2(byte[] dst, ulong src, nuint bytes);
        [DllImport(Dll)] public static extern int cuMemsetD32_v2(ulong dptr, uint value, nuint n);
        [DllImport(Dll)]
        public static extern int cuLaunchKernel(IntPtr f, uint gx, uint gy, uint gz, uint bx, uint by, uint bz,
                                                uint sharedMem, IntPtr stream, IntPtr[] kernelParams, IntPtr extra);
    }
}
