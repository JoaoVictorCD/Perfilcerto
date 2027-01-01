using System;
using System.Collections.Generic;
using System.Linq;
using PerfilCerto.Core;
using PerfilCerto.Hardware;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>A pontuação num PC de mesa com placa-mãe ASUS: um perfil só, sem gravar nada.</summary>
public class DesktopBenchTests
{
    private const ulong Gb = 1024UL * 1024 * 1024;

    [Theory]
    [InlineData(Access.ReadOnly, "ASUS", null, true)]
    [InlineData(Access.ReadOnly, "System manufacturer", "ASUSTeK COMPUTER INC.", true)]     // PC montado: só a placa-mãe diz ASUS
    [InlineData(Access.ReadOnly, "LENOVO", "LENOVO", false)]
    [InlineData(Access.ReadOnly, null, null, false)]
    [InlineData(Access.AsusBasics, "ASUSTeK COMPUTER INC.", "ASUSTeK COMPUTER INC.", false)]
    [InlineData(Access.Full, "ASUSTeK COMPUTER INC.", "ASUSTeK COMPUTER INC.", false)]
    public void OnlyAnAsusBoardOutsideANotebookIsADesktop(Access level, string? maker, string? board, bool desktop) =>
        Assert.Equal(desktop, TestedModel.IsAsusDesktop(level, maker, board));

    [Fact]
    public void TheDedicatedCardIsMeasuredEvenWhenTheIntegratedComesFirst()
    {
        var amd = new[] { (false, Gb / 8), (false, 8 * Gb) };
        var notebook = new[] { (false, Gb / 8), (true, 8 * Gb) };
        var onlyNvidia = new[] { (true, 8 * Gb) };                      // processador sem vídeo
        Assert.Equal((1, 0), (Render3D.Pick(amd, false), Render3D.Pick(amd, true)));
        Assert.Equal((1, 0), (Render3D.Pick(notebook, false), Render3D.Pick(notebook, true)));
        Assert.Equal((0, 0), (Render3D.Pick(onlyNvidia, false), Render3D.Pick(onlyNvidia, true)));
        Assert.Equal(1, Render3D.Pick(new[] { (false, 16 * Gb), (true, 4 * Gb) }, false));      // a NVIDIA tem leitura de calor
        Assert.Equal(-1, Render3D.Pick(Array.Empty<(bool, ulong)>(), false));
    }

    [Fact]
    public void OneProfileHasPointsButNoGradesNorWinner()
    {
        BenchResult Run(double fps) => new()
        {
            Profile = ProfileNames.Current, Label = ProfileNames.Label(ProfileNames.Current, ""), Adapter = "Placa X", Ok = true,
            Gt1Fps = fps, Gt2Fps = 100, CpuScore = 8000, Score = 6000,
        };
        var both = new List<BenchResult> { BenchScore.Combine(new[] { Run(200), Run(180) }) };
        Assert.Empty(ProfileGoals.Evaluate(both));
        Assert.Equal($"Perfil atual: {both.Single().Score} pontos, na placa Placa X.", BenchScore.Summary(both));
        Assert.Contains("Perfil atual", BenchReport.Text("1", DateTime.UnixEpoch, false, both));
        Assert.DoesNotContain(ProfileNames.Current, ProfileNames.All);
    }

    /// <summary>Uma placa que não informa o consumo não pode parecer econômica.</summary>
    [Fact]
    public void PowerIsMissingWhenTheCardDoesNotReportIt()
    {
        BenchResult Run(bool unknown) => new()
            { Profile = ProfileNames.Current, Ok = true, Score = 100, GraphicsScore = 1000, CpuW = 50, GpuPowerUnknown = unknown };
        Assert.Equal((50.0, 20.0), (Run(false).TotalW, Run(false).PointsPerWatt));
        Assert.Null(Run(true).TotalW);
        Assert.Null(Run(true).PointsPerWatt);
        Assert.Null(BenchScore.Combine(new[] { Run(true), Run(true) }).TotalW);
    }

    [Theory]
    [InlineData(0x8086, 128, true)]          // integrada da Intel
    [InlineData(0x8086, 6144, false)]        // Arc
    [InlineData(0x1002, 512, false)]         // AMD: não dá para saber
    [InlineData(0x10DE, 128, false)]
    public void OnlyTheIntelIntegratedCountsInsideTheCpuPower(int vendor, int megabytes, bool inside) =>
        Assert.Equal(inside, Render3D.IsIntelIntegrated((uint)vendor, (ulong)megabytes << 20));

    /// <summary>Pedido do João em 01/01/2027: sem referência de temperatura, o teste não roda.</summary>
    [Fact]
    public void WithoutTheCardTemperatureTheLoadDoesNotStart()
    {
        Assert.False(new HeatGuard(() => GpuReading.Read(null), required: true).CanStart());
        Assert.True(new HeatGuard(() => new GpuReading(45, 0, 0, 0), required: true).CanStart());
        Assert.True(new HeatGuard(() => GpuReading.Read(null), required: false).CanStart());      // notebook ASUS no modo Eco
        Assert.Equal((true, false, false), (TestedModel.NeedsHeat(Access.ReadOnly), TestedModel.NeedsHeat(Access.AsusBasics),
                                            TestedModel.NeedsHeat(Access.Full)));
    }

    [Theory]
    [InlineData(true, false, true)]          // a NVIDIA do notebook ASUS
    [InlineData(false, false, false)]        // o modo Eco dele: mede a integrada
    [InlineData(false, true, true)]          // PC de mesa ou outra marca
    public void TheNvidiaTemperatureIsAlwaysRequired(bool nvidia, bool everyCard, bool required) =>
        Assert.Equal(required, HeatGuard.RequiredFor(nvidia, everyCard));

    /// <summary>Uma falha isolada do driver não impede o teste de começar.</summary>
    [Fact]
    public void TheFirstReadingIsTriedAgain()
    {
        var readings = new Queue<int>(new[] { 0, 0, 55 });
        Assert.True(new HeatGuard(() => new GpuReading(readings.Dequeue(), 0, 0, 0), required: true).CanStart());
    }

    [Theory]
    [InlineData(new[] { 60, 0, 0, 61, 0, 0 }, true, false)]      // falhas isoladas
    [InlineData(new[] { 60, 0, 0, 0 }, true, true)]
    [InlineData(new[] { 0, 0, 0, 0 }, false, false)]
    public void TheLoadStopsWhenTheTemperatureDisappears(int[] readings, bool required, bool lost)
    {
        int i = 0;
        var guard = new HeatGuard(() => new GpuReading(readings[i++], 0, 0, 0), required);
        foreach (int temp in readings) Assert.Equal(temp, guard.Read().Temp);
        Assert.Equal(lost, guard.Lost);
    }

    [Fact]
    public void MeasuringWithoutTheTemperatureFailsBeforeAnyLoad()
    {
        using var gpu = new GpuHolder(() => null);
        var phases = new List<string>();
        var r = Benchmark3D.Measure(null, gpu, BenchTimes.Fast, () => false, phases.Add, null, heatRequired: true);
        Assert.Equal((false, HeatGuard.NoHeatText), (r.Ok, r.Reason));
        Assert.Empty(phases);
    }

    [Fact]
    public void LosingTheTemperatureEndsTheScoreAndOnlyInterruptsTheStress()
    {
        var lost = new BenchResult { Reason = HeatGuard.LostText };
        Assert.False(BenchScore.AnotherPass(new[] { lost }, 2));
        Assert.True(BenchScore.AnotherPass(new[] { new BenchResult { HeatStop = true } }, 2));
        Assert.True(BenchScore.AnotherPass(new[] { new BenchResult { Ok = true } }, 2));
        Assert.False(BenchScore.AnotherPass(new[] { new BenchResult { Ok = true } }, 1));
        Assert.True(BenchScore.AnotherPass(Array.Empty<BenchResult>(), 1));

        var stress = new Stress3DResult { LoopsPlanned = 20, Ok = false, Reason = "loop 1: " + HeatGuard.LostText };
        Assert.StartsWith("Interrompido", BenchScore.StressSummary(stress));
        stress.Reason = "loop 1: artefato";
        Assert.StartsWith("Não deu para rodar", BenchScore.StressSummary(stress));
    }

    [Fact]
    public void AFailedSingleRunSaysWhy()
    {
        BenchResult Failed(string profile) => new() { Profile = profile, Reason = "sombreamento: O driver de vídeo parou de responder." };
        Assert.Equal("A pontuação não terminou: sombreamento: O driver de vídeo parou de responder.",
                     BenchScore.Summary(new List<BenchResult> { Failed(ProfileNames.Current) }));
        Assert.Equal("Nenhum perfil terminou a pontuação.", BenchScore.Summary(new List<BenchResult> { Failed(ProfileNames.Economia) }));
    }
}
