using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PerfilCerto.Core;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>GPU simulada: estável até coreOk/memOk; acima disso falha (igual a tests/test_tuner.py).</summary>
internal sealed class FakeGpu : ITuneBackend
{
    public int CoreOk = 120, MemOk = 300, CoreMax = 1000, MemMax = 3000;
    public int? BandDropFrom, CrashAtCore, BandPeakAt;
    public bool Hot, Broken;
    public int ConfirmFlaky;
    public int Core, Mem, Recovers, StressCalls;
    public readonly List<(int, int)> Applied = new();

    public (OffsetRange Core, OffsetRange Mem) Ranges() => (new OffsetRange(-1000, CoreMax), new OffsetRange(-1000, MemMax));

    public void Apply(int core, int mem)
    {
        (Core, Mem) = (core, mem);
        Applied.Add((core, mem));
    }

    public Outcome Stress(double seconds)
    {
        StressCalls++;
        if (CrashAtCore is int c && Core >= c) throw new PcCrashed();
        if (Broken) return new Outcome(false, "erro-calculo", 300, 70);
        if (Hot) return new Outcome(false, "temperatura", 300, 90);
        double band = 300 + Mem * 0.05;
        if (BandPeakAt is int pk && Mem > pk) band = 300 + pk * 0.05 - (Mem - pk) * 0.004;   // a correção de erros começa
        if (BandDropFrom is int d && Mem >= d) band = 250;
        if (seconds >= 200 && ConfirmFlaky > 0)
        {
            ConfirmFlaky--;
            return new Outcome(false, "erro-calculo", band, 75);
        }
        if (Core > CoreOk) return new Outcome(false, "driver", band, 75);
        if (Mem > MemOk) return new Outcome(false, "erro-memoria", band, 75);
        return new Outcome(true, "", band, 75);
    }

    public void Recover() => Recovers++;
}

internal sealed class PcCrashed : Exception { }

public sealed class TunerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pc-tuner-" + Guid.NewGuid().ToString("N"));
    private string Cp => Path.Combine(_dir, "cp.json");

    public TunerTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private TuneResult Run(FakeGpu gpu) => new Tuner(gpu, new Checkpoint(Cp), stepSeconds: 1, confirmSeconds: 300).Run();

    [Fact]
    public void FindsLimitsWithMargin()
    {
        var gpu = new FakeGpu { CoreOk = 120, MemOk = 300 };
        var r = Run(gpu);
        Assert.Equal("ok", r.Status);
        Assert.Equal(120, r.CoreLimit);
        Assert.Equal(90, r.CoreFinal);                   // 2 passos finos de 15
        Assert.Equal(300, r.MemLimit);
        Assert.Equal(250, r.MemFinal);                   // 2 passos finos de 25 (antes: 2 de 100)
        Assert.Equal((0, 0), gpu.Applied[^1]);
        Assert.True(gpu.Recovers >= 1);
    }

    [Fact]
    public void CoarseThenRefinesWithHalvingSteps()
    {
        var gpu = new FakeGpu { CoreOk = 140, MemOk = 660 };
        var r = Run(gpu);
        var core = r.Steps.Where(s => s.Phase == "core").Select(s => s.Core).ToList();
        Assert.Equal(new[] { 30, 60, 90, 120, 150, 135 }, core);             // 30 em 30; falhou em 150; meio: 135
        Assert.Equal(135, r.CoreLimit);
        var mem = r.Steps.Where(s => s.Phase == "mem").Select(s => s.Mem).ToList();
        Assert.Equal(new[] { 100, 200, 300, 400, 500, 600, 700, 650, 675 }, mem);   // 700 falhou: 650 (50), 675 (25)
        Assert.Equal(650, r.MemLimit);
        Assert.Equal(600, r.MemFinal);
        Assert.Equal(WithMarginCheck(135, true, 15), r.CoreFinal);
    }

    [Fact]
    public void MemoryStopsWhereBandwidthPeaked()
    {
        // como no notebook: banda máxima em +600, um pouco menor em +650 e +675, +700 reprova
        var r = Run(new FakeGpu { CoreOk = 120, MemOk = 10_000, BandPeakAt = 600, BandDropFrom = 700 });
        Assert.Equal(675, r.MemLimit);
        Assert.Equal(600, r.MemFinal);                   // e não 625: acima de 600 não houve ganho
    }

    private static int WithMarginCheck(int good, bool failed, int fine) => Tuner.WithMargin(good, failed, fine);

    [Fact]
    public void NeverExceedsCaps()
    {
        var gpu = new FakeGpu { CoreOk = 10_000, MemOk = 10_000 };
        var r = Run(gpu);
        Assert.Equal(300, r.CoreLimit);
        Assert.Equal(285, r.CoreFinal);                  // parou no teto sem falhar: 1 passo fino
        Assert.Equal(1000, r.MemLimit);
        Assert.Equal(975, r.MemFinal);
        Assert.All(gpu.Applied, a => Assert.True(a.Item1 <= 300 && a.Item2 <= 1000));
    }

    [Fact]
    public void RespectsDriverRange()
    {
        var gpu = new FakeGpu { CoreOk = 10_000, MemOk = 10_000, CoreMax = 100, MemMax = 200 };
        var r = Run(gpu);
        Assert.True(r.CoreLimit <= 100);
        Assert.True(r.MemLimit <= 200);
        Assert.All(gpu.Applied, a => Assert.True(a.Item1 <= 100 && a.Item2 <= 200));
    }

    [Fact]
    public void UnstableFromFactoryChangesNothing()
    {
        var gpu = new FakeGpu { Broken = true };
        var r = Run(gpu);
        Assert.Equal("instavel-de-fabrica", r.Status);
        Assert.Equal(new List<(int, int)> { (0, 0), (0, 0) }, gpu.Applied);
    }

    [Fact]
    public void TooHotStops()
    {
        var r = Run(new FakeGpu { Hot = true });
        Assert.Equal("temperatura", r.Status);
        Assert.Equal(0, r.CoreFinal);
    }

    [Fact]
    public void BandwidthDropCountsAsFailure()
    {
        var r = Run(new FakeGpu { CoreOk = 60, MemOk = 10_000, BandDropFrom = 400 });
        Assert.Equal(375, r.MemLimit);                   // 400 caiu a banda; o refino aprova 350 e 375
    }

    [Fact]
    public void ConfirmFailureBacksOff()
    {
        var r = Run(new FakeGpu { CoreOk = 120, MemOk = 300, ConfirmFlaky = 2 });
        Assert.Equal("ok", r.Status);
        Assert.Equal(225, r.MemFinal);                   // recua um passo fino por vez: memória 250 → 225,
        Assert.Equal(75, r.CoreFinal);                   // núcleo 90 → 75
    }

    [Fact]
    public void ResumesAfterPcCrash()
    {
        Assert.Throws<PcCrashed>(() => Run(new FakeGpu { CoreOk = 10_000, MemOk = 300, CrashAtCore = 120 }));
        var gpu2 = new FakeGpu { CoreOk = 10_000, MemOk = 300 };     // "reiniciou o PC": mesmo checkpoint
        var r = Run(gpu2);
        Assert.Equal(105, r.CoreLimit);                  // 120 travou: o refino testa só 105, abaixo dele
        Assert.Equal(75, r.CoreFinal);
        Assert.DoesNotContain(120, gpu2.Applied.Select(a => a.Item1));
        Assert.Equal(300, r.MemLimit);
    }

    [Fact]
    public void NoSupport()
    {
        var gpu = new FakeGpu { CoreMax = 0, MemMax = 0 };
        var r = Run(gpu);
        Assert.Equal("sem-suporte", r.Status);
        Assert.Equal(0, gpu.StressCalls);
    }

    [Fact]
    public void CancelReturnsGpuToFactory()
    {
        var gpu = new FakeGpu();
        int calls = 0;
        var r = new Tuner(gpu, new Checkpoint(Cp), 1, 300, shouldStop: () => ++calls > 3).Run();
        Assert.Equal("cancelado", r.Status);
        Assert.Equal((0, 0), gpu.Applied[^1]);
        Assert.True(new Checkpoint(Cp).InProgress);              // a próxima continua de onde parou
    }
}

public sealed class LimitsAndCapsTests
{
    [Fact]
    public void Clamp()
    {
        Assert.Equal(250, Limits.ClampOffset(400, -500, 1000, 250));
        Assert.Equal(100, Limits.ClampOffset(400, -500, 100, 250));
        Assert.Equal(0, Limits.ClampOffset(-50, -500, 1000, 250));
    }

    [Fact]
    public void TempStopUsesManufacturerLimit()
    {
        Assert.Equal(82, Limits.EffectiveGpuTempStop(87));
        Assert.Equal(87, Limits.EffectiveGpuTempStop(100));
        Assert.Equal(87, Limits.EffectiveGpuTempStop(null));
    }

    private static SweepPoint P(double frac, double rate, double watts) =>
        new() { Frac = frac, Cap = frac == 1.0 ? 0 : (int)(3000 * frac), Ok = true, Rate = rate, Watts = watts };

    [Fact]
    public void ChoosesBalancedAndEconomyCaps()
    {
        var pts = new List<SweepPoint>
        {
            P(1.0, 100, 100), P(0.9, 97, 85), P(0.8, 90, 70), P(0.7, 80, 58), P(0.6, 66, 50), P(0.5, 55, 45), P(0.4, 44, 40),
        };
        var (eco, bal, why) = Optimizer.ChooseCaps(pts);
        Assert.Equal(2400, bal);     // 90% do desempenho, 1,286 por W: o mais eficiente com >= 85%
        Assert.Equal(2100, eco);     // 80 / 58 = 1,379: o mais eficiente da curva
        Assert.Contains("Equilibrado: 90%", why);
    }

    [Fact]
    public void NoReferenceFallsBack()
    {
        var (eco, bal, _) = Optimizer.ChooseCaps(new List<SweepPoint> { P(0.8, 90, 70) });
        Assert.Equal((0, 0), (eco, bal));
        Assert.Equal((1500, 2550), Optimizer.FallbackCaps(3000));
    }

    [Fact]
    public void BuildKeepsCpuPartOfExistingProfiles()
    {
        var existing = new Dictionary<string, Profile>
        {
            [ProfileNames.Equilibrado] = new() { Name = "equilibrado", AsusMode = AsusModes.Silent, SchemeGuid = "abc", CpuFreqCapMhz = 3500, Epp = 50 },
        };
        var p = Optimizer.BuildProfiles(existing, 270, 400, 1500, 2550);
        Assert.All(p.Values, x => Assert.Equal((270, 400), (x.CoreOffset, x.MemOffset)));
        Assert.Equal(AsusModes.Silent, p[ProfileNames.Equilibrado].AsusMode);      // medido pela curva da CPU: fica
        Assert.Equal("abc", p[ProfileNames.Equilibrado].SchemeGuid);
        Assert.Equal(2550, p[ProfileNames.Equilibrado].GpuClockCapMhz);
        Assert.Equal(1500, p[ProfileNames.Economia].GpuClockCapMhz);
        Assert.Equal(0, p[ProfileNames.Desempenho].GpuClockCapMhz);
        Assert.Equal((0, 80, 4), (p[ProfileNames.Economia].BoostMode, p[ProfileNames.Economia].Epp, p[ProfileNames.Economia].Sched));
        Assert.Equal((2, 0), (p[ProfileNames.Desempenho].BoostMode, p[ProfileNames.Desempenho].Epp));
        Assert.Equal(AsusModes.Silent, existing[ProfileNames.Equilibrado].AsusMode);
        Assert.Equal(0, existing[ProfileNames.Equilibrado].CoreOffset);           // não mexe no original
    }

    [Fact]
    public void ReportTextHasStepsAndSweep()
    {
        var d = new System.Text.Json.Nodes.JsonObject
        {
            ["versao"] = "1.0.0", ["inicio"] = "2026-12-14T12:00:00", ["duracao_min"] = 25.0, ["gpu"] = "RTX 5050", ["driver"] = "621.47",
            ["resultado"] = "ok", ["limite_nucleo"] = 300, ["limite_memoria"] = 600, ["final_nucleo"] = 270, ["final_memoria"] = 400,
            ["passos"] = System.Text.Json.JsonSerializer.SerializeToNode(new List<TuneStep>
            {
                new() { Phase = "core", Core = 15, Ok = true, MaxGpuTemp = 70, BandwidthGbps = 300 },
            }),
            ["eficiencia"] = new System.Text.Json.Nodes.JsonObject
            {
                ["pontos"] = System.Text.Json.JsonSerializer.SerializeToNode(new List<SweepPoint> { P(1.0, 10, 80) }),
                ["motivo"] = "teste",
            },
        };
        string t = OptimizationReport.Text(d);
        Assert.Contains("GPU: RTX 5050 (driver 621.47)", t);
        Assert.Contains("Usado (com margem): núcleo +270 MHz, memória +400 MHz", t);
        Assert.Contains("  core      núcleo +15", t);
        Assert.Contains("sem limite", t);
    }
}
