using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using MacShell;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>O processo do papel animado: fecha com um jogo aberto, volta depois e não insiste para sempre.</summary>
public class WallpaperProcessTests
{
    private DateTime _now = new(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
    private int _opened;

    // sort.exe espera a entrada acabar para sair, como o processo do vídeo
    private Process OpenStandIn() => Open("sort.exe");

    private Process Open(string program, string arguments = "")
    {
        _opened++;
        return Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, program), arguments)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
        })!;
    }

    private ProcessoDoPapel Ready(Func<Process> open)
    {
        var wallpaper = new ProcessoDoPapel(open, () => _now);
        wallpaper.Atualizar(IntPtr.Zero, false);
        Assert.Equal(0, _opened);                                                  // a barra ainda vai conferir se há um jogo
        _now += ProcessoDoPapel.EsperaDepoisDoJogo;
        return wallpaper;
    }

    [Fact]
    public void AnOpenGameClosesTheProcessAndItComesBackLater()
    {
        var wallpaper = Ready(OpenStandIn);
        wallpaper.Atualizar(IntPtr.Zero, false);
        wallpaper.Atualizar(IntPtr.Zero, false);
        Assert.Equal(1, _opened);
        using var first = Process.GetProcessById(wallpaper.Filho!.Id);

        wallpaper.DefinirJogo(@"C:\Jogos\jogo.exe");
        Assert.True(first.WaitForExit(10_000));                                    // a memória volta
        _now += TimeSpan.FromHours(1);
        wallpaper.Atualizar(IntPtr.Zero, false);
        Assert.Null(wallpaper.Filho);                                              // jogo aberto: não reabre

        wallpaper.DefinirJogo(null);
        wallpaper.Atualizar(IntPtr.Zero, false);
        Assert.Equal(1, _opened);                                                  // a abertura pode dar lugar ao jogo
        _now += ProcessoDoPapel.EsperaDepoisDoJogo;
        wallpaper.Atualizar(IntPtr.Zero, false);
        Assert.Equal(2, _opened);

        using var second = Process.GetProcessById(wallpaper.Filho!.Id);
        wallpaper.Parar();
        Assert.True(second.HasExited);                                             // a barra só fecha depois do vídeo
        wallpaper.Atualizar(IntPtr.Zero, false);
        Assert.Equal(2, _opened);
    }

    [Fact]
    public void AProcessThatKeepsFailingIsRetriedEachTimeLaterAndThenNotAtAll()
    {
        var wallpaper = Ready(() => { _opened++; throw new Win32Exception(5); });
        TimeSpan wait = ProcessoDoPapel.PrimeiraEsperaDeFalha;
        for (int i = 1; i <= ProcessoDoPapel.MaximoDeFalhas; i++, wait *= 2)
        {
            wallpaper.Atualizar(IntPtr.Zero, false);
            wallpaper.Atualizar(IntPtr.Zero, false);                                      // antes da hora: não tenta
            Assert.Equal(i, _opened);
            _now += wait;
        }
        _now += TimeSpan.FromDays(1);
        wallpaper.Atualizar(IntPtr.Zero, false);
        Assert.Equal(ProcessoDoPapel.MaximoDeFalhas, _opened);
    }

    [Fact]
    public void OnlyFallsCloseTogetherAddUp()
    {
        var wallpaper = Ready(() => Open("cmd.exe", "/c exit 3"));
        for (int i = 1; i <= ProcessoDoPapel.MaximoDeFalhas + 2; i++)
        {
            wallpaper.Atualizar(IntPtr.Zero, false);
            Assert.Equal(i, _opened);
            Assert.True(wallpaper.Filho!.WaitForExit(10_000));
            _now += ProcessoDoPapel.TempoQueZeraAsFalhas + TimeSpan.FromSeconds(1);
            wallpaper.Atualizar(IntPtr.Zero, false);                                      // percebe a queda
            Assert.Null(wallpaper.Filho);
            _now += ProcessoDoPapel.PrimeiraEsperaDeFalha;                         // sempre a primeira espera
        }
    }

    [Fact]
    public void AStuckProcessIsEndedWhenTheBarCloses()
    {
        var wallpaper = Ready(() => Open("ping.exe", "-n 60 127.0.0.1"));          // não liga para a entrada
        wallpaper.Atualizar(IntPtr.Zero, false);
        using var stuck = Process.GetProcessById(wallpaper.Filho!.Id);
        wallpaper.Parar();
        Assert.True(stuck.HasExited);
    }

    [Fact]
    public void ClosesAfterMinutesWithEveryScreenCoveredAndReopensAtOnce()
    {
        var wallpaper = Ready(OpenStandIn);
        wallpaper.Atualizar(IntPtr.Zero, true);
        Assert.Equal(0, _opened);                                                  // já coberto: nem abre
        wallpaper.Atualizar(IntPtr.Zero, false);
        Assert.Equal(1, _opened);
        using var process = Process.GetProcessById(wallpaper.Filho!.Id);

        wallpaper.Atualizar(IntPtr.Zero, true);
        _now += ProcessoDoPapel.TempoCobertoParaFechar - TimeSpan.FromSeconds(1);
        wallpaper.Atualizar(IntPtr.Zero, true);
        wallpaper.Atualizar(IntPtr.Zero, false);                                   // apareceu: conta do zero
        _now += TimeSpan.FromSeconds(2);
        wallpaper.Atualizar(IntPtr.Zero, true);
        Assert.NotNull(wallpaper.Filho);

        _now += ProcessoDoPapel.TempoCobertoParaFechar;
        wallpaper.Atualizar(IntPtr.Zero, true);
        Assert.Null(wallpaper.Filho);
        Assert.True(process.WaitForExit(10_000));
        wallpaper.Atualizar(IntPtr.Zero, true);
        Assert.Equal(1, _opened);
        wallpaper.Atualizar(IntPtr.Zero, false);
        Assert.Equal(2, _opened);
        wallpaper.Parar();
    }

    [Fact]
    public void AFallWhileCoveredWaitsForAScreenToShow()
    {
        var wallpaper = Ready(() => Open("cmd.exe", "/c exit 3"));
        wallpaper.Atualizar(IntPtr.Zero, false);
        Assert.True(wallpaper.Filho!.WaitForExit(10_000));
        wallpaper.Atualizar(IntPtr.Zero, true);
        _now += TimeSpan.FromHours(1);
        wallpaper.Atualizar(IntPtr.Zero, true);
        Assert.Equal(1, _opened);
        wallpaper.Atualizar(IntPtr.Zero, false);
        Assert.Equal(2, _opened);
        wallpaper.Parar();
    }

    [Fact]
    public void AGameThatComesAndGoesWhileCoveredDoesNotReopenTheVideo()
    {
        var wallpaper = Ready(OpenStandIn);
        wallpaper.Atualizar(IntPtr.Zero, false);
        wallpaper.DefinirJogo(@"C:\Jogos\jogo.exe");
        wallpaper.DefinirJogo(null);
        _now += TimeSpan.FromHours(1);
        wallpaper.Atualizar(IntPtr.Zero, true);
        Assert.Equal(1, _opened);
        wallpaper.Atualizar(IntPtr.Zero, false);
        Assert.Equal(2, _opened);
        wallpaper.Parar();
    }

    /// <summary>Uma queda por dia, com horas de vídeo normal e telas cobertas no meio, nunca desiste.</summary>
    [Fact]
    public void OldFallsAreForgottenWhenItClosesBecauseItIsCovered()
    {
        bool fall = true;
        var wallpaper = Ready(() => fall ? Open("cmd.exe", "/c exit 3") : OpenStandIn());
        for (int day = 0; day < ProcessoDoPapel.MaximoDeFalhas + 1; day++)
        {
            fall = true;
            wallpaper.Atualizar(IntPtr.Zero, false);
            Assert.True(wallpaper.Filho!.WaitForExit(10_000));
            wallpaper.Atualizar(IntPtr.Zero, false);                               // percebe a queda
            _now += ProcessoDoPapel.PrimeiraEsperaDeFalha;
            fall = false;
            wallpaper.Atualizar(IntPtr.Zero, false);
            _now += TimeSpan.FromHours(8);
            wallpaper.Atualizar(IntPtr.Zero, true);
            _now += ProcessoDoPapel.TempoCobertoParaFechar;
            wallpaper.Atualizar(IntPtr.Zero, true);
            Assert.Null(wallpaper.Filho);
        }
    }

    [Fact]
    public void EveryScreenMustBeCovered()
    {
        IntPtr left = 1, right = 2;
        var both = new[] { left, right };
        Assert.False(Janelas.TudoCoberto(both, new HashSet<IntPtr>(), IntPtr.Zero));
        Assert.False(Janelas.TudoCoberto(both, new HashSet<IntPtr> { left }, IntPtr.Zero));
        Assert.True(Janelas.TudoCoberto(both, new HashSet<IntPtr> { left, right }, IntPtr.Zero));
        Assert.True(Janelas.TudoCoberto(both, new HashSet<IntPtr> { left }, right));             // tela cheia na outra
        Assert.True(Janelas.TudoCoberto(Array.Empty<IntPtr>(), new HashSet<IntPtr>(), IntPtr.Zero)); // sem monitor, ninguém vê
    }
}
