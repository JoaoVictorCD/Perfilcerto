using System;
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

    public Reading Sample()
    {
        var (util, mhz, watts) = _cpu.Sample();
        int? cpuTemp = null, fanCpu = null, fanGpu = null;
        if (_asus is not null)
        {
            try
            {
                cpuTemp = _asus.CpuTemp();
                (fanCpu, fanGpu) = _asus.FansRpm();
            }
            catch (Exception) { }
        }
        bool gpuOff = _gpu.Parked;
        var nv = gpuOff ? null : _gpu.Get();
        int? gT = null, gU = null, gM = null;
        double? gW = null;
        (int, int)? vram = null;
        if (nv is not null)
        {
            try
            {
                gT = nv.Temperature();
                gU = nv.UtilizationPct();
                gM = nv.ClockMhz();
                gW = nv.PowerW();
                vram = nv.MemoryMb();
            }
            catch (Exception) { }
        }
        return new Reading(DateTime.Now, cpuTemp, util, mhz, watts, gT, gU, gM, gW, gpuOff, fanCpu, fanGpu,
                           CpuSensors.Ram(), vram);
    }

    public void Dispose() => _cpu.Dispose();
}
