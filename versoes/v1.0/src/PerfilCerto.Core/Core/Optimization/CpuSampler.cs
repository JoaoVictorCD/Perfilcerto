using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using PerfilCerto.Hardware;

namespace PerfilCerto.Core;

/// <summary>
/// Lê consumo, clock e temperatura da CPU uma vez por segundo enquanto uma carga roda.
/// Os primeiros segundos ficam de fora (pico curto do turbo).
/// </summary>
public sealed class CpuSampler : IDisposable
{
    private readonly AsusAcpi? _asus;
    private readonly ManualResetEventSlim _stop = new();
    private readonly Thread _thread;
    private readonly List<double> _watts = new();
    private readonly List<int> _mhz = new(), _temps = new();
    public int? BaseMhz { get; private set; }

    public CpuSampler(AsusAcpi? asus, int skipMs = 4000)
    {
        _asus = asus;
        _thread = new Thread(() => Loop(skipMs)) { IsBackground = true, Name = "leitura-cpu" };
        _thread.Start();
    }

    private void Loop(int skipMs)
    {
        using var cpu = new CpuSensors();
        BaseMhz = cpu.BaseMhz;
        if (_stop.Wait(skipMs)) return;
        cpu.Sample();
        while (!_stop.Wait(1000))
        {
            var (_, mhz, watts) = cpu.Sample();
            int? temp = null;
            try { temp = _asus?.CpuTemp(); } catch (Exception) { }
            lock (_watts)
            {
                if (watts is double w && w > 0) _watts.Add(w);
                if (mhz is int m && m > 0) _mhz.Add(m);
                if (temp is int t && t > 0) _temps.Add(t);
            }
        }
    }

    /// <summary>Para de ler (pode chamar mais de uma vez).</summary>
    public void Stop()
    {
        _stop.Set();
        _thread.Join(3000);
    }

    public double? AvgWatts { get { lock (_watts) return _watts.Count > 0 ? Math.Round(_watts.Average(), 1) : null; } }
    public double? MaxWatts { get { lock (_watts) return _watts.Count > 0 ? _watts.Max() : null; } }
    public int? AvgMhz { get { lock (_watts) return _mhz.Count > 0 ? (int)_mhz.Average() : null; } }
    public int? MaxMhz { get { lock (_watts) return _mhz.Count > 0 ? _mhz.Max() : null; } }
    public int? MaxTemp { get { lock (_watts) return _temps.Count > 0 ? _temps.Max() : null; } }

    public void Dispose()
    {
        Stop();
        _stop.Dispose();
    }
}
