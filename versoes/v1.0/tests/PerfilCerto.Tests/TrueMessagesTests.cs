using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;
using PerfilCerto.Core;
using PerfilCerto.Hardware;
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
    public void FirmwareIsNotCalledAMissingApp()
    {
        var none = new List<DriverUpdates.LocalDriver>();
        var firmware = new DriverItem { Title = "Thunderbolt Firmware", Version = "1.2", IsBios = true };
        DriverUpdates.Resolve(firmware, "312", none);
        Assert.Equal("sem-comparar", firmware.Status);
        var app = new DriverItem { Title = "TX Mascot", Version = "4.3.1" };
        DriverUpdates.Resolve(app, "312", none);
        Assert.Equal("nao-detectado", app.Status);
    }

    [Theory]
    [InlineData("pnputil", 0, true, false)]
    [InlineData("pnputil", 259, false, false)]
    [InlineData("pnputil", 3010, true, true)]
    [InlineData("instalador", 1641, true, true)]
    [InlineData("msi", 0, true, false)]
    public void NothingToApplyIsNotCalledInstalled(string kind, int code, bool changed, bool reboot)
    {
        var o = DriverInstaller.Explain(kind, code)!;
        Assert.Equal((changed, reboot), (o.Changed, o.Reboot));
        Assert.Equal(kind == "pnputil" && code == 0, o.Text == "instalado");
    }

    [Theory]
    [InlineData("instalador", 259)]      // só no pnputil quer dizer "nada novo"
    [InlineData("msi", 1602)]            // cancelado
    [InlineData("pnputil", 1)]
    public void OtherExitCodesAreFailures(string kind, int code) => Assert.Null(DriverInstaller.Explain(kind, code));

    [Fact]
    public void TheLastCheckRemembersThatTheNvidiaSiteFailed()
    {
        LastDriverCheck.From(new[] { Item(true), Item(false) }, DateTime.Now, null, "O site da NVIDIA não respondeu.").Save(Config.Load(ConfigFile));
        string text = LastDriverCheck.Load(Config.Load(ConfigFile))!.Describe();
        Assert.Contains("Pela lista da ASUS", text);
        Assert.Contains("O site da NVIDIA não respondeu.", text);
    }

    [Theory]
    [InlineData(80, false, null, 80)]
    [InlineData(80, true, null, 100)]
    [InlineData(80, true, "recusou", null)]
    [InlineData(null, false, null, null)]
    public void TheBarShowsTheLimitInForce(int? limit, bool once, string? problem, int? expected) =>
        Assert.Equal(expected, Battery.LimitInForce(limit, once, problem));

    [Fact]
    public void AFailedQuestionToTheBiosIsNotANo()
    {
        var (text, warning) = Battery.DescribeLimit(null, 80, false, null);
        Assert.True(warning);
        Assert.Contains("Não deu para confirmar", text);
        Assert.DoesNotContain("não tem o limite", text);
    }

    [Fact]
    public void AnUnreadableOldValueIsReported()
    {
        var values = new WindowsTweaks.Value[]
        {
            new(@"HKCU\Software\PerfilCertoTeste", "Bom", 1, RegistryValueKind.DWord), new(@"HKCU\Software\PerfilCertoTeste", "Ruim", 1, RegistryValueKind.DWord),
            new(@"HKCU\Software\PerfilCertoTeste", "NaoExistia", 1, RegistryValueKind.DWord), new(@"HKCU\Software\PerfilCertoTeste", "SemBackup", 1, RegistryValueKind.DWord),
        };
        WindowsTweaks.Saved S(string name, bool existed, object? data) => new("", name, existed, data, RegistryValueKind.DWord);
        var backup = new Dictionary<string, WindowsTweaks.Saved>
        {
            [values[0].BackupKey] = S("Bom", true, 0), [values[1].BackupKey] = S("Ruim", true, null), [values[2].BackupKey] = S("NaoExistia", false, null),
        };
        Assert.Equal(new[] { "Ruim" }, WindowsTweaks.Unreadable(values, backup));
    }

    [Fact]
    public void GoingBackTwiceDoesNotClearTheWallpaper()
    {
        string key = WindowsTweaks.WallpaperValues[0].BackupKey;
        Dictionary<string, WindowsTweaks.Saved> With(bool existed, object? data) =>
            new() { [key] = new("", "WallPaper", existed, data, RegistryValueKind.String) };
        Assert.Equal("mar.jpg", Wallpaper.ImageBefore(With(true, "mar.jpg")));
        Assert.Equal("", Wallpaper.ImageBefore(With(false, null)));            // não havia imagem: volta para nenhuma
        Assert.Null(Wallpaper.ImageBefore(With(true, null)));                  // ilegível
        Assert.Null(Wallpaper.ImageBefore(new Dictionary<string, WindowsTweaks.Saved>()));    // já voltou no primeiro clique
    }

    [Fact]
    public void ALockedConfigIsNotCalledNoProfiles()
    {
        Assert.Contains("Ainda não há perfis", ProfileService.WhyMissing(ProfileNames.Economia, Config.Load(ConfigFile)));
        File.WriteAllText(ConfigFile, "{}");
        using (new FileStream(ConfigFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            string why = ProfileService.WhyMissing(ProfileNames.Economia, Config.Load(ConfigFile))!;
            Assert.Contains("Não deu para ler o config.json", why);
            Assert.DoesNotContain("Ainda não há perfis", why);
        }
        var factory = Config.Load(ConfigFile);
        factory.Source = Config.SourceFactory;
        Assert.Null(ProfileService.WhyMissing(ProfileNames.Economia, factory));
    }

    [Fact]
    public void WithoutBiosAccessTheAdviceIsToReopen()
    {
        string text = Battery.DescribeLimit(false, 80, false, Battery.NoBiosAccess).Text;
        Assert.Contains("abra de novo", text);
        Assert.DoesNotContain("tenta de novo", text);
        Assert.DoesNotContain("escolha outro limite", text);

        string noLimit = Battery.DescribeLimit(null, null, false, Battery.NoBiosAccess).Text;
        Assert.Contains("abra de novo", noLimit);
        Assert.DoesNotContain("a cada minuto", noLimit);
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
    [InlineData(true, false, "Só aparece com o estilo Mac")]
    [InlineData(false, true, "não existe mais")]
    public void TheVideoIsChosenNotPlaying(bool exists, bool bar, string expected)
    {
        string text = MacShellSettings.DescribeVideo(@"C:\videos\mar.mp4", exists, bar);
        Assert.StartsWith("Escolhido: mar.mp4", text);
        Assert.Contains(expected, text);
        Assert.DoesNotContain("Tocando", text);
    }
}
