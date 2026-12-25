using System;
using System.Collections.Generic;
using System.IO;
using PerfilCerto.Core;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>Os textos da tela só afirmam o que aconteceu mesmo.</summary>
public sealed class TrueMessagesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pc-test-").FullName;
    private string ConfigFile => Path.Combine(_dir, "config.json");
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static DriverItem Item(bool bios, string status = "em-dia") => new() { Title = bios ? "BIOS" : "Áudio", IsBios = bios, Status = status };

    [Fact]
    public void UpToDateNeedsBothAsusLists()
    {
        Assert.Null(DriverCheck.MissingFrom(new[] { Item(true), Item(false) }));
        Assert.Equal("a lista de drivers", DriverCheck.MissingFrom(new[] { Item(true) }));
        Assert.Equal("a BIOS", DriverCheck.MissingFrom(new[] { Item(false) }));

        Assert.Equal("Tudo em dia. ", new DriverCheck(new() { Item(true), Item(false) }, null, null).Headline());
        string partial = new DriverCheck(new() { Item(true) }, "a lista de drivers", null).Headline();
        Assert.DoesNotContain("Tudo em dia", partial);
        Assert.Contains("não mandou a lista de drivers", partial);
        string news = new DriverCheck(new() { Item(true, "nova") }, "a lista de drivers", null).Headline();
        Assert.StartsWith("1 atualização disponível (a da BIOS é feita à mão). ", news);
        Assert.Contains("não mandou", news);
    }

    [Fact]
    public void AnIncompleteDriverCheckIsStillIncompleteAfterReopening()
    {
        LastDriverCheck.From(new[] { Item(true) }, DateTime.Now, "a lista de drivers").Save(Config.Load(ConfigFile));
        string text = LastDriverCheck.Load(Config.Load(ConfigFile))!.Describe();
        Assert.DoesNotContain("tudo em dia", text);
        Assert.Contains("não mandou a lista de drivers", text);
    }

    [Fact]
    public void TheNvidiaSiteIsOnlyBlamedWhenItFailed()
    {
        Assert.Contains("direto do site da NVIDIA", new DriverCheck(new(), null, null).Sources());
        string text = new DriverCheck(new(), null, "O site da NVIDIA não lista esta placa.").Sources();
        Assert.Contains("não lista esta placa", text);
        Assert.DoesNotContain("não respondeu", text);
        Assert.Contains("Vale a lista da ASUS", text);
        var nothing = new DriverCheck(new() { Item(true) }, DriverCheck.MissingFrom(new[] { Item(true) }), "O site da NVIDIA não respondeu.");
        Assert.DoesNotContain("Vale a lista da ASUS", nothing.Sources());
    }

    [Fact]
    public void WithoutBiosAccessTheAdviceIsToReopen()
    {
        string text = Battery.DescribeLimit(false, 80, false, Battery.NoBiosAccess).Text;
        Assert.Contains("abra de novo", text);
        Assert.DoesNotContain("tenta de novo", text);
        Assert.DoesNotContain("escolha outro limite", text);
    }

    [Fact]
    public void FullChargeOnceDoesNotAdviseWhatWouldCancelIt()
    {
        string text = Battery.DescribeLimit(true, 80, true, "A BIOS recusou o pedido.").Text;
        Assert.StartsWith("A carga até 100% foi pedida, mas", text);
        Assert.DoesNotContain("escolha outro limite", text);
    }

    [Theory]
    [InlineData(true, 80, false, null, "Limite de 80%", false)]
    [InlineData(true, 80, true, null, "Carregando até 100%", false)]
    [InlineData(true, 80, false, "A BIOS recusou o pedido.", "pode não estar valendo", true)]
    [InlineData(true, 80, true, "A BIOS recusou o pedido.", "pode não estar valendo", true)]
    [InlineData(true, null, false, null, "Nenhum limite", false)]
    [InlineData(false, 80, false, null, "não tem o limite", false)]
    [InlineData(false, 80, false, "Sem acesso à BIOS.", "pode não estar valendo. Sem acesso", true)]
    public void TheChargeLimitOnlyCountsWhenTheBiosTookIt(bool supported, int? limit, bool once, string? problem, string expected, bool warning)
    {
        var (text, warn) = Battery.DescribeLimit(supported, limit, once, problem);
        Assert.Contains(expected, text);
        Assert.Equal(warning, warn);
    }

    [Fact]
    public void AProfileThatWasNotAppliedIsNotCalledActive()
    {
        var no = SwitchResult.NotApplied(ProfileNames.Manual, "O perfil Manual ainda não foi configurado.");
        Assert.Equal("Manual não foi ativado. O perfil Manual ainda não foi configurado.", no.Describe());
        Assert.Contains("não foi ativado", no.DescribeActivation());

        var ok = new SwitchResult(ProfileNames.Equilibrado, 1.2, new List<string>(), Applied: true);
        Assert.StartsWith("✓ Equilibrado ativo", ok.Describe());
        Assert.Equal("Perfil Equilibrado ativado.", ok.DescribeActivation());

        var warned = new SwitchResult(ProfileNames.Equilibrado, 1.2, new List<string> { "Sem placa." }, Applied: true);
        Assert.DoesNotContain("✓", warned.Describe());
        Assert.Contains("com aviso", warned.DescribeActivation());
        Assert.Contains("Sem placa.", warned.DescribeActivation());
    }

    [Fact]
    public void ACancelledScoreIsNotCalledUnstarted()
    {
        Assert.Contains("Não deu para começar", BenchRestore.WithoutResults(null));
        string cancelled = BenchRestore.WithoutResults(new BenchRestore("O perfil de antes voltou.", true));
        Assert.Contains("cancelada antes do primeiro resultado", cancelled);
        Assert.Contains("O perfil de antes voltou.", cancelled);
        Assert.DoesNotContain("Não deu para começar", cancelled);
    }

    [Fact]
    public void TheGraphicsCardIsOnlyOnWhenItAnswered()
    {
        static Reading R(int? temp, int? mhz, bool off) => new(DateTime.Now, 50, 1, 1000, 5, temp, null, mhz, null, off, null, null, null, null);
        Assert.Equal(Reading.GpuUnknown, Reading.GpuState(null));
        Assert.Equal(Reading.GpuIsOff, Reading.GpuState(R(null, null, true)));
        Assert.Equal(Reading.GpuNoReading, Reading.GpuState(R(null, null, false)));
        Assert.Equal(Reading.GpuIsOn, Reading.GpuState(R(null, 0, false)));      // dormindo: ligada, sem uso
        Assert.Equal(Reading.GpuIsOn, Reading.GpuState(R(45, 1500, false)));
    }

    [Theory]
    [InlineData(true, true, "pausa sozinho")]
    [InlineData(true, false, "Só aparece com a barra")]
    [InlineData(false, true, "não existe mais")]
    public void TheVideoIsChosenNotPlaying(bool exists, bool bar, string expected)
    {
        string text = MacShellSettings.DescribeVideo(@"C:\videos\mar.mp4", exists, bar);
        Assert.StartsWith("Escolhido: mar.mp4", text);
        Assert.Contains(expected, text);
        Assert.DoesNotContain("Tocando", text);
    }
}
