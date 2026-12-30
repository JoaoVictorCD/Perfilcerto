using System;
using System.Collections.Generic;
using PerfilCerto.Hardware;

namespace PerfilCerto.Core;

/// <summary>Uma leitura de todos os sensores.</summary>
public sealed record Reading(
    DateTime Time,
    int? CpuTemp, double? CpuUtil, int? CpuMhz, double? CpuW,
    int? GpuTemp, int? GpuUtil, int? GpuMhz, double? GpuW, bool GpuOff,
    int? FanCpuRpm, int? FanGpuRpm,
    (int UsedMb, int TotalMb)? Ram, (int UsedMb, int TotalMb)? Vram)
{
    public const string GpuUnknown = "desconhecida", GpuIsOff = "desligada", GpuNoReading = "sem-leitura", GpuIsOn = "ligada";

    /// <summary>O estado da placa dedicada por esta leitura: "ligada" só quando ela respondeu.</summary>
    public static string GpuState(Reading? r) =>
        r is null ? GpuUnknown : r.GpuOff ? GpuIsOff : r.GpuTemp is null && r.GpuMhz is null ? GpuNoReading : GpuIsOn;
}

/// <summary>Lê os sensores sob demanda (a janela pede no ritmo de SensorPace, só
/// enquanto está aberta, e o canal de estado a cada 2 s, se houver alguém ouvindo).</summary>
public sealed class SensorMonitor : IDisposable
{
    private readonly AsusAcpi? _asus;
    private readonly GpuHolder _gpu;
    private readonly CpuSensors _cpu = new();

    public SensorMonitor(AsusAcpi? asus, GpuHolder gpu)
    {
        _asus = asus;
        _gpu = gpu;
    }

    // As ventoinhas mudam devagar: ler a cada 3 s poupa chamadas à BIOS da ASUS (cada uma passa pelo ACPI).
    private (int? Cpu, int? Gpu) _fans;
    private DateTime _fansAt = DateTime.MinValue;
    private readonly Dictionary<string, DateTime> _slowLogged = new();

    private readonly object _sampleGate = new();
    private Reading? _last;

    /// <summary>
    /// A leitura mais recente: quem pedir de novo em menos de 0,9 s (a janela e o canal de estado)
    /// recebe a mesma, sem medir duas vezes. Uma medição por vez (o uso da CPU é a diferença entre
    /// duas leituras seguidas: duas pessoas lendo ao mesmo tempo estragariam a conta).
    /// </summary>
    public Reading Sample()
    {
        lock (_sampleGate)
        {
            if (_last is not null && DateTime.Now - _last.Time < TimeSpan.FromMilliseconds(900)) return _last;
            _last = SampleNow();
            return _last;
        }
    }

    private Reading SampleNow()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var (util, mhz, watts) = _cpu.Sample();
        Slow("CPU (contadores do Windows)", clock);
        int? cpuTemp = null;
        if (_asus is not null)
        {
            try
            {
                clock.Restart();
                cpuTemp = _asus.CpuTemp();
                Slow("temperatura da CPU (BIOS da ASUS)", clock);
                if (DateTime.UtcNow - _fansAt > TimeSpan.FromSeconds(3))
                {
                    clock.Restart();
                    _fans = _asus.FansRpm();
                    _fansAt = DateTime.UtcNow;
                    Slow("ventoinhas (BIOS da ASUS)", clock);
                }
            }
            catch (Exception) { }
        }
        bool gpuOff = _gpu.Parked;
        clock.Restart();
        var nv = gpuOff ? null : _gpu.Get();
        int? gT = null, gU = null, gM = null;
        double? gW = null;
        (int, int)? vram = null;
        Slow("placa NVIDIA (abrir o NVML)", clock);
        if (nv is not null)
        {
            try
            {
                gT = _gpuTemp.Read(() => nv.Temperature(), Slow);
                (gU, gM, gW) = _gpuLoad.Read(NvidiaDevice.IsAsleep(), gT is not null,
                                             () => nv.UtilizationPct(), () => nv.ClockMhz(), () => nv.PowerW(), Slow);
                vram = _gpuVram.Read(() => nv.MemoryMb(), Slow);
            }
            catch (Exception) { }
        }
        return new Reading(DateTime.Now, cpuTemp, util, mhz, watts, gT, gU, gM, gW, gpuOff, _fans.Cpu, _fans.Gpu,
                           CpuSensors.Ram(), vram);
    }

    /// <summary>Por que a placa se segura agora (só a tela do jogo pede). null = sem resposta, ou sem uso na última leitura:
    /// aí nem se pergunta, para não acordá-la.</summary>
    public ulong? GpuClockReasons()
    {
        lock (_sampleGate)
        {
            if (_last?.GpuUtil is not > 0 || _gpu.Parked || NvidiaDevice.IsAsleep()) return null;
            try { return _gpu.Get() is { } nv ? _gpuReasons.Read(() => nv.ClockReasons(), Slow) : null; }
            catch (Exception ex) when (ex is NvmlException or EntryPointNotFoundException) { return null; }     // driver antigo não tem a função
        }
    }

    private readonly GpuLoadReader _gpuLoad = new();
    private readonly PacedRead<int?> _gpuTemp = new("temperatura da placa (NVML)");
    private readonly PacedRead<ulong?> _gpuReasons = new("motivos da placa (NVML)");
    private readonly PacedRead<(int, int)?> _gpuVram = new("memória da placa (NVML)");

    /// <summary>Anota no registro uma leitura que demorou (no máximo uma vez por minuto para cada uma).</summary>
    private void Slow(string what, System.Diagnostics.Stopwatch clock)
    {
        double ms = clock.Elapsed.TotalMilliseconds;
        if (ms < 100) return;
        if (_slowLogged.TryGetValue(what, out var at) && DateTime.UtcNow - at < TimeSpan.FromMinutes(1)) return;
        _slowLogged[what] = DateTime.UtcNow;
        Log.Info($"Leitura lenta: {what} levou {ms:0} ms");
    }

    public void Dispose() => _cpu.Dispose();
}
