using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using PerfilCerto.Core;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>As regras por trás do menu de perfis, dos cartões, do diagnóstico e da última verificação de drivers.</summary>
public sealed class UsabilityTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pc-uso-" + Guid.NewGuid().ToString("N"));
    private string ConfigFile => Path.Combine(_dir, "config.json");

    public UsabilityTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    private static Check NewCheck(string name, string state) => new() { Nome = name, Estado = state };

    [Theory]
    [InlineData("""{"formato":"x","resultados":[]}""")]
    [InlineData("""{"formato":2,"resultados":[{"pontos":"muitos"}]}""")]
    [InlineData("""{"formato":2,"rapido":"sim","resultados":[]}""")]
    [InlineData("""{"formato":2}""")]
    public void ADamagedScoreReportDoesNotHideTheOlderOne(string damaged)
    {
        static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();
        var last = BenchReport.FirstReadable(new[]
        {
            ("nova", Parse(damaged)), ("antiga", Parse("""{"formato":2,"rapido":true,"inicio":"2026-12-20T11:00:00","resultados":[]}""")),
        });
        Assert.Equal("antiga", last?.Folder);
    }

    [Theory]
    [InlineData("perfilcerto", "equilibrado", "perfilcerto", "equilibrado", null, null, true, "voltou")]
    [InlineData("perfilcerto", "equilibrado", "perfilcerto", "equilibrado", null, "GPU indisponível.", true, "GPU indisponível.")]
    [InlineData("perfilcerto", "equilibrado", "fabrica", "equilibrado", null, null, false, "PerfilCerto")]
    [InlineData("fabrica", "economia", "fabrica", "desempenho", null, null, false, "de fábrica")]
    [InlineData("perfilcerto", "economia", "perfilcerto", "economia", "Arquivo preso.", null, false, "Arquivo preso.")]
    [InlineData("perfilcerto", null, "perfilcerto", "desempenho", null, null, true, "Desempenho ficou ativo")]
    public void TheScoreOnlySaysTheProfileCameBackWhenItDid(string source, string? profile, string nowSource, string? nowProfile,
                                                            string? problem, string? warning, bool confirmed, string expected)
    {
        var r = BenchRestore.From(source, profile, nowSource, nowProfile, problem, warning is null ? Array.Empty<string>() : new[] { warning });
        Assert.Equal(confirmed, r.Confirmed);
        Assert.Contains(expected, r.Text);
        Assert.Equal(expected == "voltou", r.Text == "O perfil de antes voltou.");
    }

    [Fact]
    public void DiagnosticShowsFailuresThenWarningsAndKeepsTheRestInOrder()
    {
        var (problems, rest) = Check.Split(new[]
        {
            NewCheck("a", Check.Ok), NewCheck("b", Check.Aviso), NewCheck("c", Check.NA), NewCheck("d", Check.Falha), NewCheck("e", Check.Aviso),
        });
        Assert.Equal(new[] { "d", "b", "e" }, problems.Select(c => c.Nome));
        Assert.Equal(new[] { "a", "c" }, rest.Select(c => c.Nome));
    }

    [Fact]
    public void UnknownDiagnosticStateIsNotLost()
    {
        var (problems, rest) = Check.Split(new[] { NewCheck("x", "outro") });
        Assert.Empty(problems);
        Assert.Single(rest);
    }

    [Fact]
    public void OnlyProfilesWithSomethingToApplyCanBeChosen()
    {
        var cfg = Config.Load(ConfigFile);
        Assert.False(cfg.CanChoose(ProfileNames.Economia));
        Assert.False(cfg.CanChoose(ProfileNames.Manual));

        cfg.Source = Config.SourceFactory;                         // os de fábrica não precisam de medição
        Assert.True(cfg.CanChoose(ProfileNames.Economia));
        Assert.False(cfg.CanChoose(ProfileNames.Manual));

        cfg.Manual = new Profile();
        Assert.True(cfg.CanChoose(ProfileNames.Manual));
    }

    [Fact]
    public void CardUsesTheScoreOfTheSameProfileAndSource()
    {
        var results = new List<BenchResult>
        {
            new() { Profile = ProfileNames.Economia, Source = Config.SourceFactory, Score = 5000, Ok = true },
            new() { Profile = ProfileNames.Economia, Source = Config.SourcePerfilCerto, Score = 6000, Ok = true },
            new() { Profile = ProfileNames.Desempenho, Source = Config.SourcePerfilCerto, Score = 9000, Ok = false },
        };
        Assert.Equal(6000, BenchScore.For(results, ProfileNames.Economia, Config.SourcePerfilCerto)?.Score);
        Assert.Equal(5000, BenchScore.For(results, ProfileNames.Economia, Config.SourceFactory)?.Score);
        Assert.Null(BenchScore.For(results, ProfileNames.Desempenho, Config.SourcePerfilCerto));   // falhou: não vira medida
        Assert.Null(BenchScore.For(results, ProfileNames.Equilibrado, Config.SourcePerfilCerto));
    }

    [Fact]
    public void LastDriverCheckSurvivesReopening()
    {
        var when = new DateTime(2026, 12, 23, 10, 5, 0);
        LastDriverCheck.From(new[]
        {
            new DriverItem { Title = "Placa de vídeo", Status = "nova" },
            new DriverItem { Title = "Áudio", Status = "em-dia" },
            new DriverItem { Title = "BIOS", Status = "nova", IsBios = true },
        }, when).Save(Config.Load(ConfigFile));

        var back = LastDriverCheck.Load(Config.Load(ConfigFile));
        Assert.NotNull(back);
        Assert.Equal(when, back.When);
        Assert.Equal(new[] { "Placa de vídeo", "BIOS" }, back.New);
        Assert.True(back.BiosNew);
        Assert.Contains("23/12/2026 10:05", back.Describe());
        Assert.Contains("2 atualizações disponíveis", back.Describe());
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"drivers_verificacao": 5}""")]
    [InlineData("""{"drivers_verificacao": {"quando": 7, "novos": []}}""")]
    [InlineData("""{"drivers_verificacao": {"quando": "ontem", "novos": []}}""")]
    [InlineData("""{"drivers_verificacao": {"quando": "2026-12-23T10:05:00"}}""")]
    [InlineData("""{"drivers_verificacao": {"quando": "2026-12-23T10:05:00", "novos": [3]}}""")]
    [InlineData("""{"drivers_verificacao": {"quando": "2026-12-23T10:05:00", "novos": [], "bios": "sim"}}""")]
    public void DamagedDriverCheckIsIgnored(string json)
    {
        File.WriteAllText(ConfigFile, json);
        Assert.Null(LastDriverCheck.Load(Config.Load(ConfigFile)));
    }

    [Fact]
    public void SavingTheDriverCheckKeepsTheOtherSettings()
    {
        File.WriteAllText(ConfigFile, """{"perfil_ativo": "economia", "chave_desconhecida": 1}""");
        LastDriverCheck.From(Array.Empty<DriverItem>(), DateTime.Now).Save(Config.Load(ConfigFile));
        var root = Config.Load(ConfigFile).Root;
        Assert.Equal("economia", (string?)root["perfil_ativo"]);
        Assert.Equal(1, (int?)root["chave_desconhecida"]);
    }

    [Fact]
    public void HeatExplanationUsesTheSameLimitsAsTheColors()
    {
        string text = Heat.Explain(Heat.CpuWarmC, Heat.CpuHotC);
        Assert.Contains("85 °C", text);
        Assert.Contains("95 °C", text);
    }
}
