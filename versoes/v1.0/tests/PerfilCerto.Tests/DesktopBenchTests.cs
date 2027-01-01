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

    [Fact]
    public void AFailedSingleRunSaysWhy()
    {
        BenchResult Failed(string profile) => new() { Profile = profile, Reason = "sombreamento: O driver de vídeo parou de responder." };
        Assert.Equal("A pontuação não terminou: sombreamento: O driver de vídeo parou de responder.",
                     BenchScore.Summary(new List<BenchResult> { Failed(ProfileNames.Current) }));
        Assert.Equal("Nenhum perfil terminou a pontuação.", BenchScore.Summary(new List<BenchResult> { Failed(ProfileNames.Economia) }));
    }
}
