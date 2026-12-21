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
    (int UsedMb, int TotalMb)? Ram, (int UsedMb, int TotalMb)? Vram);

/// <summary>Lê os sensores sob demanda (a janela pede uma vez por segundo, só
/// enquanto está aberta: na bandeja, a GPU pode dormir).</summary>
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
                gU = _gpuUtil.Read(() => nv.UtilizationPct(), Slow);
                gM = _gpuClock.Read(() => nv.ClockMhz(), Slow);
                gW = _gpuPower.Read(() => nv.PowerW(), Slow);
                vram = _gpuVram.Read(() => nv.MemoryMb(), Slow);
            }
            catch (Exception) { }
        }
        return new Reading(DateTime.Now, cpuTemp, util, mhz, watts, gT, gU, gM, gW, gpuOff, _fans.Cpu, _fans.Gpu,
                           CpuSensors.Ram(), vram);
    }

    // Cada leitura da NVIDIA por conta própria. Com a placa parada, o Windows a deixa dormir, e ler
    // uso, clock ou consumo a acorda (~0,5 s cada; a temperatura e a memória não). Ler isso todo
    // segundo deixava a placa sempre acordada (gasto e possíveis engasgos). A leitura que demora
    // passa a ser feita a cada 20 s, tempo para a placa voltar a dormir; quando a placa está em uso
    // a leitura é rápida e volta a ser a cada segundo.
    private readonly Paced<int?> _gpuTemp = new("temperatura da placa (NVML)");
    private readonly Paced<int?> _gpuUtil = new("uso da placa (NVML)");
    private readonly Paced<int?> _gpuClock = new("clock da placa (NVML)");
    private readonly Paced<double?> _gpuPower = new("consumo da placa (NVML)");
    private readonly Paced<(int, int)?> _gpuVram = new("memória da placa (NVML)");

    private sealed class Paced<T>(string name)
    {
        private const double SlowMs = 150;
        private const int SlowEverySeconds = 20;
        private T _value = default!;
        private DateTime _next = DateTime.MinValue;

        public T Read(Func<T> read, Action<string, System.Diagnostics.Stopwatch> slow)
        {
            if (DateTime.UtcNow < _next) return _value;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            _value = read();
            bool isSlow = clock.Elapsed.TotalMilliseconds >= SlowMs;
            _next = DateTime.UtcNow + TimeSpan.FromSeconds(isSlow ? SlowEverySeconds : 0);
            slow(name + (isSlow ? $" (placa dormindo?); próxima em {SlowEverySeconds} s" : ""), clock);
            return _value;
        }
    }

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
