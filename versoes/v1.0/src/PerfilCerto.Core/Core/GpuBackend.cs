using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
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

    private (int, double, int) Sample() =>
        (_nvml.Temperature() ?? 0, _nvml.PowerW() ?? 0, _nvml.ClockMhz() ?? 0);

    public Outcome Stress(double seconds)
    {
        var sw = Stopwatch.StartNew();
        var r = _stress.Run(seconds, Sample, TempStop);
        // Uma queda do driver pode não aparecer como erro do CUDA: confere o log do Windows.
        if (r.Ok && Diagnostics.CountDisplayResets((long)sw.Elapsed.TotalMilliseconds + 5000) > 0)
        {
            r.Ok = false;
            r.Reason = "driver";
            r.Details.Add("O Windows registrou uma reinicialização do driver de vídeo.");
        }
        _log($"    {r.MaxGpuTemp} °C, {r.AvgPowerW:0} W, {r.MaxCoreMhz} MHz, banda {r.BandwidthGbps ?? 0:0} GB/s" +
             (r.Details.Count > 0 ? " — " + string.Join("; ", r.Details) : ""));
        return new Outcome(r.Ok, r.Reason, r.BandwidthGbps, r.MaxGpuTemp)
        {
            MaxCoreMhz = r.MaxCoreMhz, AluRate = r.AluRate, AvgPowerW = r.AvgPowerW,
        };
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
    }
}
