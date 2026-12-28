using System;
using System.Threading.Tasks;
using PerfilCerto.Core;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>Devolver a memória da janela fechada: quando pode, e o que a cópia só com o ícone recebe.</summary>
public class TrayReturnTests
{
    private static readonly TimeSpan Long = TimeSpan.FromHours(1);

    [Theory]
    [InlineData(120, true)]
    [InlineData(119, false)]
    [InlineData(null, false)]       // aberta, nunca aberta ou fechada com algo em andamento
    public void OnlyAfterTheWindowIsClosedForAWhile(int? seconds, bool expected) =>
        Assert.Equal(expected, TrayReturn.ShouldReturn(seconds is int s ? TimeSpan.FromSeconds(s) : null, Long, Long, busy: false, problem: false));

    [Theory]
    [InlineData(59, 3600, false, false)]     // aviso na tela
    [InlineData(3600, 59, false, false)]     // acabou de acordar ou de mudar a tomada
    [InlineData(3600, 3600, true, false)]    // teste, troca ou instalação
    [InlineData(3600, 3600, false, true)]    // limite recusado ou placa sem responder
    public void NothingInProgressIsCut(int sinceNotice, int sincePower, bool busy, bool problem) =>
        Assert.False(TrayReturn.ShouldReturn(Long, TimeSpan.FromSeconds(sinceNotice), TimeSpan.FromSeconds(sincePower), busy, problem));

    [Theory]
    [InlineData(true, "1.0.0-alpha.99")]
    [InlineData(false, null)]
    [InlineData(null, null)]
    public void TheNextCopyGetsWhatThisOneKnew(bool? onAc, string? version)
    {
        var sent = new TrayReturn.Handover(onAc, version);
        string[] args = TrayReturn.Arguments(sent);
        Assert.Contains("--bandeja", args);          // nunca abre a janela sozinho
        Assert.Equal(sent, TrayReturn.Parse(args));
    }

    [Fact]
    public void ANormalStartIsNotAHandover()
    {
        Assert.Null(TrayReturn.Parse([]));
        Assert.Null(TrayReturn.Parse(["--bandeja"]));
        Assert.Null(TrayReturn.Parse(["--atualizado", "--tomada=sim"]));
    }

    [Fact]
    public void AnUnknownPowerAnswerIsNotTrusted() => Assert.Null(TrayReturn.Parse(["--recolhido", "--tomada=talvez"])!.OnAc);

    /// <summary>A passagem com a cópia nova simulada. Devolve o resultado, quanto esperou, se encerrou a nova e se saiu.</summary>
    private static async Task<(TrayReturn.Outcome Outcome, TimeSpan Waited, bool Dropped, bool Left)> Pass(
        double? readyAfter = null, double? exitsAfter = null, bool wanted = true)
    {
        var now = TimeSpan.Zero;
        bool dropped = false, left = false;
        bool Reached(double? s) => s is double at && now >= TimeSpan.FromSeconds(at);
        var outcome = await TrayReturn.PassAsync(() => Reached(readyAfter), () => Reached(exitsAfter), () => wanted,
            () => dropped = true, () => left = true, t => { now += t; return Task.CompletedTask; });
        return (outcome, now, dropped, left);
    }

    [Fact]
    public async Task ItOnlyLeavesAfterTheNextCopyIsReady()
    {
        var r = await Pass(readyAfter: 1);
        Assert.Equal((TrayReturn.Outcome.Passed, TimeSpan.FromSeconds(1), false, true), r);
    }

    [Theory]
    [InlineData(null, null, 20)]      // não responde: o prazo acaba
    [InlineData(null, 0.5, 0.5)]      // caiu ao abrir: não espera o prazo
    [InlineData(1.0, 1.0, 1)]         // avisou e caiu em seguida
    public async Task IfTheNextCopyFailsThisOneStays(double? ready, double? exits, double waited)
    {
        var r = await Pass(ready, exits);
        Assert.Equal((TrayReturn.Outcome.NextFailed, TimeSpan.FromSeconds(waited), true, false), r);
    }

    [Fact]
    public async Task OpeningTheWindowMeanwhileKeepsThisCopy()
    {
        var r = await Pass(readyAfter: 1, wanted: false);
        Assert.Equal((TrayReturn.Outcome.NoLongerWanted, TimeSpan.FromSeconds(1), true, false), r);
    }
}
