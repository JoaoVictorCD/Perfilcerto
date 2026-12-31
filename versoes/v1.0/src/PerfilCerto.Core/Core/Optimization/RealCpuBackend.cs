using System;
using System.Diagnostics;
using System.Threading;
using PerfilCerto.Hardware;

namespace PerfilCerto.Core;

/// <summary>A CPU de verdade, com o plano de energia do Equilibrado ativo.</summary>
public sealed class RealCpuBackend : ICpuBackend
{
    private readonly AsusAcpi? _asus;
    private readonly bool _meter;

    public RealCpuBackend(AsusAcpi? asus, string schemeGuid)
    {
        _asus = asus;
        PowerPlans.Activate(schemeGuid);
        using var s = new CpuSensors();
        _meter = s.HasPowerMeter;
    }

    public bool HasModes => _asus is not null;
    public bool CanMeasure => _meter;

    public void SetMode(int mode)
    {
        if (_asus is null) return;
        _asus.SetMode(mode);
        Thread.Sleep(2000);
    }

    private int? Temp()
    {
        try { return _asus?.CpuTemp(); } catch (Exception) { return null; }
    }

    public int? CoolDown(double maxSeconds, Func<bool> stop)
    {
        var sw = Stopwatch.StartNew();
        int? t = Temp();
        while (t is int v && v > CpuCurve.CoolC && sw.Elapsed.TotalSeconds < maxSeconds && !stop())
        {
            Thread.Sleep(2000);
            t = Temp();
        }
        return t;
    }

    public CpuCurvePoint Measure(double seconds)
    {
        using var sampler = new CpuSampler(_asus);
        var r = CpuLoad.Run(seconds);
        sampler.Stop();
        return new CpuCurvePoint
        {
            Rate = Math.Round(r.Mips, 2), Watts = sampler.AvgWatts, Temp = sampler.MaxTemp, Mhz = sampler.AvgMhz,
            Balance = Math.Round(r.Balance, 2),
        };
    }
}
