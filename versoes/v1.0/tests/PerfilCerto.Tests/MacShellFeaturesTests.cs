using System;
using System.IO;
using System.Linq;
using PerfilCerto.Core;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>Sozinha: troca a pasta do MacShell, que é uma só para o programa todo, e outro teste escreveria o log nela.</summary>
[CollectionDefinition(nameof(MacShellFeaturesTests), DisableParallelization = true)]
public class MacShellFeaturesCollection;

/// <summary>Instalar e desinstalar cada função do estilo Mac (só o config.txt, sem abrir a barra).</summary>
[Collection(nameof(MacShellFeaturesTests))]
public sealed class MacShellFeaturesTests : IDisposable
{
    private const string Bar = MacShellFeatures.Bar, Widgets = MacShellFeatures.Widgets, Video = MacShellFeatures.Video;
    private readonly string _dir = Directory.CreateTempSubdirectory("perfilcerto-funcoes-").FullName;
    private string Settings => Path.Combine(_dir, "config.txt");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string[] Installed(bool running = true) =>
        MacShellFeatures.All.Select(f => f.Key).Where(k => MacShellFeatures.Installed(k, running, Settings)).ToArray();

    [Fact]
    public void AnOldFileKeepsEverythingItHad()
    {
        File.WriteAllText(Settings, "tema=escuro\r\npapel_animado=C:\\v\\mar.mp4\r\n");      // de antes de existir a escolha
        Assert.Equal(new[] { Bar, Widgets, Video }, Installed());
        Assert.Empty(Installed(running: false));
    }

    [Theory]
    [InlineData(Bar)]
    [InlineData(Widgets)]
    public void TheFirstInstallBringsOnlyWhatWasAsked(string key)
    {
        MacShellFeatures.Mark(key, running: false, file: Settings);
        Assert.Equal(new[] { key }, Installed());
    }

    [Fact]
    public void InstallingAnotherKeepsTheFirstAndUninstallingKeepsTheChoices()
    {
        MacShellFeatures.Mark(Widgets, running: false, file: Settings);
        MacShellFeatures.Mark(Bar, running: true, file: Settings);
        Assert.Equal(new[] { Bar, Widgets }, Installed());
        MacShellSettings.Write("tamanho_icone", "64", Settings);
        MacShellFeatures.Clear(Bar, Settings);
        Assert.Equal(new[] { Widgets }, Installed());
        Assert.Equal("64", MacShellSettings.Read(Settings)["tamanho_icone"]);
    }

    [Theory]
    [InlineData("barra=nao\r\nwidgets=nao\r\npapel_animado=\r\n", false)]      // o processo fecha sozinho
    [InlineData("barra=nao\r\nwidgets=sim\r\n", true)]
    [InlineData("barra=nao\r\nwidgets=nao\r\npapel_animado=C:\\v\\mar.mp4\r\n", true)]
    [InlineData("tema=escuro\r\n", true)]
    public void TheProcessOnlyStaysOpenWithSomethingInstalled(string content, bool expected)
    {
        string? before = global::MacShell.Programa.Pasta;
        try
        {
            global::MacShell.Programa.Pasta = _dir;
            File.WriteAllText(Settings, content);
            Assert.Equal(expected, global::MacShell.Config.Carregar().TemOQueMostrar);
        }
        finally { global::MacShell.Programa.Pasta = before; }
    }

    [Theory]
    [InlineData(null, "escuro", false)]         // quem já usa a barra continua com ela transparente
    [InlineData("sim", "escuro", true)]
    [InlineData("sim", "claro", true)]
    [InlineData("nao", "claro", false)]
    public void SolidBarChosenInTheTabChangesOnlyTheTopBar(string? solid, string theme, bool opaque)
    {
        string? before = global::MacShell.Programa.Pasta;
        try
        {
            global::MacShell.Programa.Pasta = _dir;
            MacShellSettings.Write("tema", theme, Settings);
            if (solid is not null) MacShellSettings.Write("barra_solida", solid, Settings);
            var config = global::MacShell.Config.Carregar();
            var chosen = global::MacShell.Tema.Criar(config.Escuro, config.BarraSolida);
            var normal = global::MacShell.Tema.Criar(config.Escuro);
            static System.Windows.Media.Color Of(System.Windows.Media.Brush b) => ((System.Windows.Media.SolidColorBrush)b).Color;
            Assert.Equal(opaque, Of(chosen.FundoBarra).A == 255);
            Assert.Equal(Of(normal.FundoBarra).R, Of(chosen.FundoBarra).R);       // a mesma cor, só sem transparência
            Assert.Equal(Of(normal.FundoDock), Of(chosen.FundoDock));
        }
        finally { global::MacShell.Programa.Pasta = before; }
    }

    [Fact]
    public void AnimatedWallpaperNeedsAVideo() =>
        Assert.Throws<ArgumentException>(() => MacShellFeatures.Mark(Video, running: true, file: Settings));

    [Fact]
    public void EveryOptionBelongsToAFeature() =>
        Assert.All(MacShellSettings.Options, o => Assert.True(o.For.Length > 0 && o.For.All(f => MacShellFeatures.All.Any(x => x.Key == f)), o.Key));

    [Fact]
    public void OnlyVideosInTheFolderCountAsCopies()
    {
        File.WriteAllText(Path.Combine(_dir, "mar.MP4"), "x");
        File.WriteAllText(Path.Combine(_dir, "anotacoes.txt"), "x");
        string inside = Directory.CreateDirectory(Path.Combine(_dir, "outra")).FullName;
        File.WriteAllText(Path.Combine(inside, "lago.mp4"), "x");
        Assert.Equal(new[] { "mar.MP4" }, VideoCopies.List(_dir).Select(f => f.Name));
        Assert.Empty(VideoCopies.List(Path.Combine(_dir, "nao-existe")));
    }

    [Theory]
    [InlineData(null, null, "")]
    [InlineData(200, null, "Memória em uso agora: 200 MB no estilo Mac, sem contar o vídeo.")]
    [InlineData(200, 900, "Memória em uso agora: 200 MB no estilo Mac, sem contar o vídeo; 900 MB no papel animado.")]
    public void MemoryTextShowsOnlyWhatIsOpen(int? bar, int? video, string expected) =>
        Assert.Equal(expected, MacShellHost.DescribeMemory(bar, video));

    /// <summary>Com só o vídeo instalado, a tela ainda explicava o dock (visto em 25/12/2026).</summary>
    [Fact]
    public void TheDockIsExplainedOnlyWithTheBar()
    {
        Assert.Contains("dock", MacShellSettings.Note(barInstalled: true));
        Assert.DoesNotContain("dock", MacShellSettings.Note(barInstalled: false));
        Assert.DoesNotContain("barra", MacShellSettings.Note(barInstalled: false));
    }

    /// <summary>Uma opção que também aparece sem a barra não pode falar dela.</summary>
    [Fact]
    public void OptionsShownWithoutTheBarDoNotMentionIt() =>
        Assert.All(MacShellSettings.Options.Where(o => !o.For.Contains(MacShellFeatures.Bar) || o.For.Length > 1),
                   o => Assert.DoesNotMatch("(?i)barra|dock", o.Label));
}
