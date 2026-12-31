using System;
using System.IO;
using PerfilCerto.Core;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>Ler as opções do estilo Mac para a tela nunca falha, nem com o config.txt preso.</summary>
public sealed class MacShellReadingTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"perfilcerto-teste-{Guid.NewGuid():N}.txt");

    public void Dispose() => File.Delete(_file);

    [Fact]
    public void ReadsWhatTheFileHas()
    {
        File.WriteAllText(_file, "barra=nao\r\nwidgets=sim\r\npapel_animado=C:\\video.mp4\r\n");

        var now = MacShellReading.Load(MacShellReading.None, _file);

        Assert.Null(now.Problem);
        Assert.False(now.Installed(MacShellFeatures.Bar, running: true));
        Assert.True(now.Installed(MacShellFeatures.Widgets, running: true));
        Assert.True(now.Installed(MacShellFeatures.Video, running: true));
        Assert.False(now.Installed(MacShellFeatures.Widgets, running: false));
    }

    [Fact]
    public void BlockedFileKeepsTheLastReadingAndSaysWhy()
    {
        File.WriteAllText(_file, "barra=nao\r\nwidgets=sim\r\n");
        var before = MacShellReading.Load(MacShellReading.None, _file);

        MacShellReading blocked;
        using (new FileStream(_file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            blocked = MacShellReading.Load(before, _file);

        Assert.Equal(before.Values, blocked.Values);
        Assert.Contains("outro programa está usando o arquivo", blocked.Problem);
        Assert.Null(MacShellReading.Load(blocked, _file).Problem);        // solto o arquivo, o aviso some
    }

    [Fact]
    public void BlockedBeforeTheFirstReadingShowsNothingAsInstalled()
    {
        File.WriteAllText(_file, "barra=sim\r\n");
        using var held = new FileStream(_file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var blocked = MacShellReading.Load(MacShellReading.None, _file);

        Assert.NotNull(blocked.Problem);
        Assert.False(blocked.Installed(MacShellFeatures.Bar, running: true));
    }
}
