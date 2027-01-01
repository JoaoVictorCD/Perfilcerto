using System;
using System.Linq;
using PerfilCerto.Core;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>CPU simulada, parecida com a do TUF F16 (igual ao DemoCpuBackend da versão Python).</summary>
internal sealed class FakeCpu : ICpuBackend
{
    public double SilentFactor = 0.88, Drift;
    public int Mode = AsusModes.Balanced, Count;
    public bool HasModes { get; init; } = true;
    public bool CanMeasure { get; init; } = true;

    public void SetMode(int mode) => Mode = mode;
    public int? CoolDown(double maxSeconds, Func<bool> stop) => 55;

    public CpuCurvePoint Measure(double seconds)
    {
        Count++;
        double f = (Mode == AsusModes.Silent ? SilentFactor : 1.0) * (1 - Drift * Count);
        return new CpuCurvePoint
        {
            Rate = Math.Round(58.0 * f, 2), Watts = Math.Round(14 + 66 * Math.Pow(f, 2.6), 1),
            Temp = (int)(60 + 35 * f * f), Mhz = (int)(4450 * f),
        };
    }
}

public sealed class CpuCurveTests
{
    private static CpuCurve.Outcome Run(FakeCpu cpu, Func<int, double?>? gpu = null) =>
        CpuCurve.Sweep(cpu, true, _ => { }, null, () => false, gpu);

    [Fact]
    public void SilentWinsWhenEfficient()
    {
        var cpu = new FakeCpu { SilentFactor = 0.88 };
        var o = Run(cpu, m => m == AsusModes.Balanced ? 100.0 : 97.0);
        Assert.Equal(AsusModes.Silent, o.AsusMode);
        Assert.Equal(new[] { "Equilibrado", "Silencioso", "Equilibrado (de novo)" },
                     o.Report["pontos"]!.AsArray().Select(p => (string?)p!["rotulo"]).ToArray());
        Assert.Equal(AsusModes.Balanced, cpu.Mode);                 // termina no modo Equilibrado
    }

    [Fact]
    public void DriftInvalidates()
    {
        var o = Run(new FakeCpu { Drift = 0.05 });
        Assert.Null(o.AsusMode);                                    // a medição não vale: o perfil fica como está
        Assert.Contains("diferiram", o.Message);
    }

    [Fact]
    public void SilentTooSlowKeepsBalanced()
    {
        var o = Run(new FakeCpu { SilentFactor = 0.6 });
        Assert.Equal(AsusModes.Balanced, o.AsusMode);
    }

    [Fact]
    public void Threshold80IsTheRealTufCase()
    {
        var o = Run(new FakeCpu { SilentFactor = 0.848 }, _ => 100.0);
        Assert.Equal(AsusModes.Silent, o.AsusMode);
    }

    /// <summary>A placa passou do limite de calor (ou falhou) no Silencioso: antes a comparação era pulada e ele vencia.</summary>
    [Fact]
    public void ACardThatCannotFinishInSilentKeepsBalanced()
    {
        var o = Run(new FakeCpu(), m => m == AsusModes.Balanced ? 100.0 : null);
        Assert.Equal(AsusModes.Balanced, o.AsusMode);
        Assert.Contains("placa de vídeo", o.Message);
    }

    [Fact]
    public void GpuDropKeepsBalanced()
    {
        var o = Run(new FakeCpu(), m => m == AsusModes.Balanced ? 100.0 : 80.0);
        Assert.Equal(AsusModes.Balanced, o.AsusMode);
        Assert.Contains("placa de vídeo", o.Message);
    }

    [Fact]
    public void NoAsusOrNoMeter()
    {
        Assert.Null(Run(new FakeCpu { HasModes = false }).AsusMode);
        Assert.Null(Run(new FakeCpu { CanMeasure = false }).AsusMode);
    }

    [Fact]
    public void CpuLoadIsCorrectAndMeasured()
    {
        var r = CpuLoad.Run(0.3, rounds: 1000, workers: 2);
        Assert.True(r.Ok);
        Assert.True(r.RoundsOk > 0);
        Assert.True(r.Mips > 0);
        Assert.True(r.MaxThread > 0 && r.Balance > 0 && r.Balance <= 1);
    }

    /// <summary>Num PC ocupado, as threads podem demorar a começar mais que o tempo pedido (aconteceu no GitHub, com 0,3 s).</summary>
    [Fact]
    public void EveryCoreIsCheckedEvenIfTheTimeIsAlreadyOver()
    {
        var r = CpuLoad.Run(0, rounds: 1000, workers: 2);
        Assert.True(r.Ok);
        Assert.Equal(2, r.RoundsOk);
        Assert.Equal(1, r.MinThread);
    }
}
