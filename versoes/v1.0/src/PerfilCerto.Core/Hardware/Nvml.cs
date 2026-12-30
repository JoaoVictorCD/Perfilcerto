using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

// Vale para todas as DLLs do Core, que são do Windows ou do driver: sem o driver da NVIDIA, a busca iria
// também ao PATH, que inclui pastas do usuário, e o agente carregaria dali.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace PerfilCerto.Hardware;

public sealed class NvmlException : Exception
{
    public int Code { get; }
    public NvmlException(string function, int code) : base($"{function} falhou com código NVML {code}{Nvml.Explain(code)}") => Code = code;
    /// <summary>O mesmo erro, repassado pelo agente com a mensagem original.</summary>
    public NvmlException(int code, string message) : base(message) => Code = code;
    public bool NotSupported => Code == Nvml.ErrorNotSupported;
    /// <summary>Erros que costumam passar sozinhos logo depois de a placa acordar ou ser religada.</summary>
    public bool Transient => Code is Nvml.ErrorUnknown or Nvml.ErrorGpuIsLost;
}

/// <summary>
/// Placa de vídeo NVIDIA pela NVML (nvml.dll, que vem com o driver): sensores,
/// offsets de clock (driver 555+) e limite de clock. Uma chamada de cada vez no
/// programa inteiro: fechar a conexão no meio de uma leitura de outra thread
/// pode derrubar o programa (v0.5.1).
/// </summary>
public sealed class Nvml : IDisposable
{
    public const int ClockGraphics = 0, ClockMem = 2;
    public const int ErrorNotSupported = 3, ErrorInsufficientSize = 7, ErrorGpuIsLost = 15, ErrorUnknown = 999;

    /// <summary>O que os códigos que importam querem dizer (lista oficial da NVIDIA, nvmlReturn_t).</summary>
    public static string Explain(int code) => code switch
    {
        4 => ": sem permissão para falar com o driver",
        9 => ": driver da NVIDIA não carregado",
        ErrorGpuIsLost => ": placa inacessível",
        16 => ": a placa precisa ser reiniciada",
        _ => "",
    };

    private static readonly object Gate = new();
    private IntPtr _dev;
    private bool _open;

    private Nvml() { }

    /// <summary>Abre a primeira placa NVIDIA; null se não houver driver ou placa (ou se ela estiver desligada).</summary>
    /// <summary>Por que a última tentativa de abrir falhou ("" = abriu).</summary>
    public static string LastOpenError { get; private set; } = "";

    public static Nvml? TryOpen()
    {
        var n = new Nvml();
        try
        {
            n.Init();
            LastOpenError = "";
            return n;
        }
        catch (Exception ex) when (ex is NvmlException or DllNotFoundException or EntryPointNotFoundException)
        {
            LastOpenError = ex.Message;
            n.Dispose();
            return null;
        }
    }

    private void Init()
    {
        Check("nvmlInit_v2", Native.nvmlInit_v2());
        _open = true;
        Check("nvmlDeviceGetHandleByIndex_v2", Native.nvmlDeviceGetHandleByIndex_v2(0, out _dev));
    }

    private static void Check(string fn, int code)
    {
        if (code != 0) throw new NvmlException(fn, code);
    }

    private T Locked<T>(Func<T> f)
    {
        lock (Gate) return f();
    }

    public void Dispose()
    {
        lock (Gate)
        {
            if (_open) Native.nvmlShutdown();
            _open = false;
        }
    }

    /// <summary>Repete ajustes em erros passageiros (999 ou GPU perdida), reabrindo a conexão.</summary>
    private void Retry(Action action, int attempts = 3)
    {
        for (int i = 0; ; i++)
        {
            try
            {
                action();
                return;
            }
            catch (NvmlException ex) when (ex.Transient && i < attempts - 1)
            {
                Thread.Sleep(2000);
                try
                {
                    lock (Gate)
                    {
                        if (_open) Native.nvmlShutdown();
                        _open = false;
                        Init();
                    }
                }
                catch (NvmlException) { }
            }
        }
    }

    // -- leituras --------------------------------------------------------------
    public string Name() => Locked(() =>
    {
        var sb = new StringBuilder(96);
        return Native.nvmlDeviceGetName(_dev, sb, 96) == 0 ? sb.ToString() : "GPU NVIDIA";
    });

    public string DriverVersion() => Locked(() =>
    {
        var sb = new StringBuilder(80);
        return Native.nvmlSystemGetDriverVersion(sb, 80) == 0 ? sb.ToString() : "?";
    });

    /// <summary>Temperatura em que o fabricante começa a reduzir o clock (slowdown).</summary>
    public int? SlowdownTemperature() => Locked(() =>
        Native.nvmlDeviceGetTemperatureThreshold(_dev, 1, out uint t) == 0 ? (int)t : (int?)null);

    public int? Temperature() => Locked(() => Native.nvmlDeviceGetTemperature(_dev, 0, out uint t) == 0 ? (int)t : (int?)null);

    /// <summary>
    /// Consumo da placa. Uma leitura absurda (acima de 400 W; já veio 3864 W com a placa acordando)
    /// é descartada: senão ela estica a escala do gráfico e estraga médias.
    /// </summary>
    public double? PowerW() => Locked(() => Native.nvmlDeviceGetPowerUsage(_dev, out uint mw) == 0 && mw <= MaxSanePowerMw
        ? mw / 1000.0 : (double?)null);

    private const uint MaxSanePowerMw = 400_000;

    public int? ClockMhz(int type = ClockGraphics) =>
        Locked(() => Native.nvmlDeviceGetClockInfo(_dev, type, out uint mhz) == 0 ? (int)mhz : (int?)null);

    public int? MaxClockMhz(int type = ClockGraphics) =>
        Locked(() => Native.nvmlDeviceGetMaxClockInfo(_dev, type, out uint mhz) == 0 ? (int)mhz : (int?)null);

    public int? UtilizationPct() =>
        Locked(() => Native.nvmlDeviceGetUtilizationRates(_dev, out Native.Utilization u) == 0 ? (int)u.Gpu : (int?)null);

    public (int UsedMb, int TotalMb)? MemoryMb() => Locked(() =>
        Native.nvmlDeviceGetMemoryInfo(_dev, out Native.Memory m) == 0
            ? ((int)(m.Used / 1048576), (int)(m.Total / 1048576))
            : ((int, int)?)null);

    /// <summary>Por que a placa está segurando o clock, em bits (GameLimit); null = o driver não informa.</summary>
    public ulong? ClockReasons() =>
        Locked(() => Native.nvmlDeviceGetCurrentClocksEventReasons(_dev, out ulong reasons) == 0 ? reasons : (ulong?)null);

    /// <summary>Processos usando a placa (gráficos e cálculo). null = o driver não informa.</summary>
    public List<uint>? RunningPids() => Locked(() =>
    {
        var pids = new HashSet<uint>();
        bool answered = false;
        var arr = new Native.ProcessInfo[64];
        foreach (ProcessQuery fn in new ProcessQuery[]
                 { Native.nvmlDeviceGetGraphicsRunningProcesses_v3, Native.nvmlDeviceGetComputeRunningProcesses_v3 })
        {
            uint count = 64;
            int rc = fn(_dev, ref count, arr);
            if (rc == ErrorInsufficientSize) return new List<uint> { uint.MaxValue };   // muitos: com certeza em uso
            if (rc != 0) continue;
            answered = true;
            for (int i = 0; i < Math.Min(count, 64u); i++) pids.Add(arr[i].Pid);
        }
        return answered ? new List<uint>(pids) : null;
    });

    // -- ajustes -----------------------------------------------------------------
    public (int Current, int Min, int Max) GetOffset(int clockType)
    {
        var info = Native.ClockOffset.Create(clockType, 0);
        Retry(() => Locked(() => { Check("nvmlDeviceGetClockOffsets", Native.nvmlDeviceGetClockOffsets(_dev, ref info)); return 0; }));
        return (info.ClockOffsetMHz, info.MinClockOffsetMHz, info.MaxClockOffsetMHz);
    }

    // Os três ajustes exigem administrador: sem ele, vão pelo agente (Elevation.Gpu).
    public void SetOffset(int clockType, int mhz)
    {
        if (Elevation.Gpu is { } agent) agent.SetOffset(clockType, mhz);
        else SetOffsetHere(clockType, mhz);
    }

    public void LockMaxClock(int maxMhz)
    {
        if (Elevation.Gpu is { } agent) agent.LockMaxClock(maxMhz);
        else LockMaxClockHere(maxMhz);
    }

    public void ResetLockedClock()
    {
        if (Elevation.Gpu is { } agent) agent.ResetLockedClock();
        else ResetLockedClockHere();
    }

    public void SetOffsetHere(int clockType, int mhz)
    {
        var info = Native.ClockOffset.Create(clockType, mhz);
        Retry(() => Locked(() => { Check("nvmlDeviceSetClockOffsets", Native.nvmlDeviceSetClockOffsets(_dev, ref info)); return 0; }));
    }

    public void LockMaxClockHere(int maxMhz) =>
        Retry(() => Locked(() => { Check("nvmlDeviceSetGpuLockedClocks", Native.nvmlDeviceSetGpuLockedClocks(_dev, 0, (uint)maxMhz)); return 0; }));

    public void ResetLockedClockHere() => Locked(() => Native.nvmlDeviceResetGpuLockedClocks(_dev));

    /// <summary>Volta tudo ao padrão de fábrica.</summary>
    public void ResetAll()
    {
        foreach (int c in new[] { ClockGraphics, ClockMem })
        {
            try { SetOffset(c, 0); } catch (NvmlException) { }
        }
        ResetLockedClock();
    }

    private delegate int ProcessQuery(IntPtr dev, ref uint count, Native.ProcessInfo[] infos);

    private static class Native
    {
        private const string Dll = "nvml.dll";

        [StructLayout(LayoutKind.Sequential)]
        public struct Utilization { public uint Gpu; public uint Memory; }

        [StructLayout(LayoutKind.Sequential)]
        public struct Memory { public ulong Total; public ulong Free; public ulong Used; }

        [StructLayout(LayoutKind.Sequential)]
        public struct ProcessInfo { public uint Pid; public ulong UsedGpuMemory; public uint GpuInstanceId; public uint ComputeInstanceId; }

        /// <summary>nvmlClockOffset_v1 (24 bytes); versão = tamanho | (1 &lt;&lt; 24).</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct ClockOffset
        {
            public uint Version;
            public int Type;
            public int PState;
            public int ClockOffsetMHz;
            public int MinClockOffsetMHz;
            public int MaxClockOffsetMHz;

            public static ClockOffset Create(int type, int mhz) => new()
            {
                Version = (uint)Marshal.SizeOf<ClockOffset>() | (1u << 24),
                Type = type,
                PState = 0,
                ClockOffsetMHz = mhz,
            };
        }

        [DllImport(Dll)] public static extern int nvmlInit_v2();
        [DllImport(Dll)] public static extern int nvmlShutdown();
        [DllImport(Dll)] public static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr dev);
        [DllImport(Dll)] public static extern int nvmlDeviceGetTemperatureThreshold(IntPtr dev, int type, out uint temp);
        [DllImport(Dll, CharSet = CharSet.Ansi)] public static extern int nvmlSystemGetDriverVersion(StringBuilder version, uint len);
        [DllImport(Dll, CharSet = CharSet.Ansi)] public static extern int nvmlDeviceGetName(IntPtr dev, StringBuilder name, uint len);
        [DllImport(Dll)] public static extern int nvmlDeviceGetTemperature(IntPtr dev, int sensor, out uint temp);
        [DllImport(Dll)] public static extern int nvmlDeviceGetPowerUsage(IntPtr dev, out uint mw);
        [DllImport(Dll)] public static extern int nvmlDeviceGetClockInfo(IntPtr dev, int type, out uint mhz);
        [DllImport(Dll)] public static extern int nvmlDeviceGetMaxClockInfo(IntPtr dev, int type, out uint mhz);
        [DllImport(Dll)] public static extern int nvmlDeviceGetUtilizationRates(IntPtr dev, out Utilization u);
        [DllImport(Dll)] public static extern int nvmlDeviceGetCurrentClocksEventReasons(IntPtr dev, out ulong reasons);
        [DllImport(Dll)] public static extern int nvmlDeviceGetMemoryInfo(IntPtr dev, out Memory m);
        [DllImport(Dll)] public static extern int nvmlDeviceGetGraphicsRunningProcesses_v3(IntPtr dev, ref uint count, [Out] ProcessInfo[] infos);
        [DllImport(Dll)] public static extern int nvmlDeviceGetComputeRunningProcesses_v3(IntPtr dev, ref uint count, [Out] ProcessInfo[] infos);
        [DllImport(Dll)] public static extern int nvmlDeviceGetClockOffsets(IntPtr dev, ref ClockOffset info);
        [DllImport(Dll)] public static extern int nvmlDeviceSetClockOffsets(IntPtr dev, ref ClockOffset info);
        [DllImport(Dll)] public static extern int nvmlDeviceSetGpuLockedClocks(IntPtr dev, uint min, uint max);
        [DllImport(Dll)] public static extern int nvmlDeviceResetGpuLockedClocks(IntPtr dev);
    }
}
