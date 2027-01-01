using System;
using System.Diagnostics;
using System.Threading;
using PerfilCerto.Hardware;

namespace PerfilCerto.Core;

/// <summary>A GPU de verdade vista pelo algoritmo: NVML + estresse CUDA + log do Windows.</summary>
public sealed class GpuBackend : ITuneBackend
{
    private readonly Nvml _nvml;
    private readonly GpuStress _stress;
    private readonly Action<string> _log;
    public int TempStop { get; }
    /// <summary>Espera máxima pela leitura depois de o driver reiniciar (escolha, não medida).</summary>
    private const int RecoverSeconds = 15;

    public GpuBackend(Nvml nvml, GpuStress stress, Action<string> log)
    {
        _nvml = nvml;
        _stress = stress;
        _log = log;
        TempStop = Limits.EffectiveGpuTempStop(nvml.SlowdownTemperature());
    }

    public (OffsetRange Core, OffsetRange Mem) Ranges()
    {
        try
        {
            var core = _nvml.GetOffset(Nvml.ClockGraphics);
            var mem = _nvml.GetOffset(Nvml.ClockMem);
            return (new OffsetRange(core.Min, core.Max), new OffsetRange(mem.Min, mem.Max));
        }
        catch (NvmlException ex) when (ex.NotSupported)
        {
            return (new OffsetRange(0, 0), new OffsetRange(0, 0));
        }
    }

    public void Apply(int core, int mem)
    {
        _nvml.SetOffset(Nvml.ClockGraphics, core);
        _nvml.SetOffset(Nvml.ClockMem, mem);
        Thread.Sleep(1000);                                  // dá tempo para o driver aplicar
    }

    public Outcome Stress(double seconds)
    {
        var guard = new HeatGuard(() => GpuReading.Read(_nvml), required: true);
        if (!guard.CanStart()) return Blind();
        (int, double, int) Sample()
        {
            var g = guard.Read();
            return (g.Temp, g.PowerW, g.CoreMhz);
        }
        var sw = Stopwatch.StartNew();
        var r = _stress.Run(seconds, Sample, TempStop, () => guard.Lost);
        // Uma queda do driver pode não aparecer como erro do CUDA: confere o log do Windows.
        if (r.Ok && Diagnostics.CountDisplayResets((long)sw.Elapsed.TotalMilliseconds + 5000) > 0)
        {
            r.Ok = false;
            r.Reason = "driver";
            r.Details.Add("O Windows registrou uma reinicialização do driver de vídeo.");
        }
        // Depois do driver: se ele reiniciou, a leitura some junto, e o motivo é ele
        if (r.Ok && guard.Lost) return Blind();
        _log($"    {r.MaxGpuTemp} °C, {r.AvgPowerW:0} W, {r.MaxCoreMhz} MHz, banda {r.BandwidthGbps ?? 0:0} GB/s" +
             (r.Details.Count > 0 ? " — " + string.Join("; ", r.Details) : ""));
        return new Outcome(r.Ok, r.Reason, r.BandwidthGbps, r.MaxGpuTemp)
        {
            MaxCoreMhz = r.MaxCoreMhz, AluRate = r.AluRate, AvgPowerW = r.AvgPowerW,
        };
    }

    private Outcome Blind()
    {
        _log("    A temperatura da placa de vídeo não está sendo lida: teste interrompido.");
        return new Outcome(false, "sem-temperatura");
    }

    /// <summary>Estresse com o clock máximo limitado (varredura de eficiência). NvmlException se a GPU recusar.</summary>
    public Outcome Measure(int capMhz, double seconds)
    {
        if (capMhz > 0) _nvml.LockMaxClock(capMhz);
        try
        {
            return Stress(seconds);
        }
        finally
        {
            _nvml.ResetLockedClock();
        }
    }

    public void Recover()
    {
        _log("  O driver de vídeo reiniciou (esperado neste teste). Recuperando...");
        _stress.Reopen();                                    // a referência continua valendo
        // A NVML pode levar alguns segundos para voltar a responder; sem esperar, o próximo teste pararia à toa
        for (int i = 0; i < RecoverSeconds && _nvml.Temperature() is null; i++) Thread.Sleep(1000);
    }
}
