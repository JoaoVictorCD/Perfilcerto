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
}
