using System;
using System.IO;
using PerfilCerto.Core;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>Economia ao sair da tomada e o perfil de antes na volta.</summary>
public sealed class PlugSwitchTests : IDisposable
{
    private const string Eco = ProfileNames.Economia, Balanced = ProfileNames.Equilibrado, Fast = ProfileNames.Desempenho;
    private readonly string _dir = Directory.CreateTempSubdirectory("perfilcerto-tomada-").FullName;
    private string File => Path.Combine(_dir, "config.json");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private void Choose(string profile, bool? enabled = null)
    {
        var cfg = Config.Load(File);
        cfg.ActiveProfile = profile;
        if (enabled is bool on) cfg.EconomyOnBattery = on;
        cfg.Save();
    }

    /// <summary>O que o programa faz: decide, grava e troca.</summary>
    private string? Power(bool? onAc)
    {
        var (to, problem) = PlugSwitch.Advance(onAc, switching: false, File);
        Assert.Null(problem);
        if (to is not null) Choose(to);
        if (to is not null && onAc == true) Assert.Null(PlugSwitch.Finish(File));
        return to;
    }

    [Fact]
    public void LeavingThePlugGoesToEconomyAndComingBackRestores()
    {
        Choose(Fast, enabled: true);
        Assert.Equal(Eco, Power(false));
        Assert.Null(Power(false));                 // a mesma saída não troca duas vezes
        Assert.Equal(Fast, Power(true));
        Assert.Null(Power(true));
        Assert.Equal(Eco, Power(false));           // e funciona de novo
    }

    [Fact]
    public void AProfileChosenOnBatteryIsKept()
    {
        Choose(Balanced, enabled: true);
        Power(false);
        Choose(Fast);
        Assert.Null(Power(false));
        Assert.Null(Power(true));
        Assert.Equal(Fast, Config.Load(File).ActiveProfile);
        Assert.Null(Config.Load(File).PluggedProfile);
    }

    /// <summary>O cabo volta com a troca para o Economia em andamento (leva até 13 s): o perfil ativo ainda é o de antes.</summary>
    [Fact]
    public void ThePlugComingBackDuringTheSwitchDoesNotGetStuckInEconomy()
    {
        Choose(Fast, enabled: true);
        Assert.Equal(Eco, PlugSwitch.Advance(false, switching: false, File).SwitchTo);
        Assert.Null(PlugSwitch.Advance(true, switching: true, File).SwitchTo);     // ainda trocando
        Choose(Eco);                                                              // terminou
        Assert.Equal(Fast, Power(true));
    }

    [Fact]
    public void AReturnThatFailedIsTriedAgain()
    {
        Choose(Fast, enabled: true);
        Power(false);
        Assert.Equal(Fast, PlugSwitch.Advance(true, switching: false, File).SwitchTo);     // e a troca não foi feita
        Assert.Equal(Fast, Power(true));
        Assert.Equal(Eco, Power(false));
    }

    [Fact]
    public void AlreadyInEconomyStaysThereOnBothSides()
    {
        Choose(Eco, enabled: true);
        Assert.Null(Power(false));
        Choose(Fast);                              // escolha na bateria: a conferência de cada minuto não desfaz
        Assert.Null(Power(false));
        Choose(Eco);
        Assert.Null(Power(true));
    }

    [Theory]
    [InlineData(false, false)]                     // opção desligada
    [InlineData(true, null)]                       // o Windows não sabe da tomada
    public void NothingChangesWhenOffOrUnknown(bool enabled, bool? onAc)
    {
        Choose(Balanced, enabled);
        Assert.Null(Power(onAc));
        Assert.Null(Config.Load(File).PluggedProfile);
    }

    [Fact]
    public void WithoutAChosenProfileNothingChanges() => Assert.Null(PlugSwitch.Decide(true, false, null, null));

    [Fact]
    public void TurnedOnWhileOnBatteryWaitsForTheNextTime()
    {
        Choose(Balanced);
        Assert.Null(PlugSwitch.SetEnabled(true, onAc: false, File));
        Assert.Null(Power(false));
        Assert.Null(Power(true));
        Assert.Equal(Eco, Power(false));
    }

    [Fact]
    public void TurnedOffForgetsTheProfile()
    {
        Choose(Fast, enabled: true);
        Power(false);
        Assert.Null(PlugSwitch.SetEnabled(false, onAc: false, File));
        Assert.Null(Power(true));
        Assert.Equal(Eco, Config.Load(File).ActiveProfile);
    }

    [Fact]
    public void ABrokenRememberedValueIsIgnored()
    {
        System.IO.File.WriteAllText(File, "{\"economia_na_bateria\": true, \"perfil_ativo\": \"desempenho\", \"perfil_da_tomada\": 7}");
        Assert.Equal(Eco, Power(false));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(255, null)]
    public void TheUnknownAnswerFromWindowsIsNotBattery(byte line, bool? expected) => Assert.Equal(expected, Battery.ReadAc(line));

    private bool Offer(bool? onAc = false, bool allowed = true, bool canShow = true) =>
        PlugSwitch.TakeOffer(onAc, _ => allowed, () => canShow, File);

    [Fact]
    public void TheOfferAppearsOnlyOnce()
    {
        Choose(Balanced);
        Assert.False(Offer(onAc: true));
        Assert.False(Offer(onAc: null));
        Assert.True(Offer());
        Assert.False(Offer());
        Assert.False(Config.Load(File).EconomyOnBattery);      // só apresenta: não liga nada
    }

    /// <summary>Tela bloqueada ou jogo: a única vez não pode se perder sem ninguém ver.</summary>
    [Fact]
    public void AnOfferNobodyWouldSeeWaits()
    {
        Choose(Balanced);
        Assert.False(Offer(canShow: false));
        Assert.False(Offer(allowed: false));
        Assert.True(Offer());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhoAlreadyChoseGetsNoOffer(bool enabled)
    {
        Choose(Balanced);
        Assert.Null(PlugSwitch.SetEnabled(enabled, onAc: true, File));
        Assert.False(Offer());
    }

    [Fact]
    public void InEconomyThereIsNothingToOffer()
    {
        Choose(Eco);
        Assert.False(Offer());
        Choose(Balanced);
        Assert.True(Offer());
    }

    /// <summary>Sem conseguir gravar que apareceu, o aviso voltaria a cada minuto: melhor não mostrar.</summary>
    [Fact]
    public void WithoutSavingThereIsNoOffer()
    {
        Choose(Balanced);
        using var busy = new FileStream(File, FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.False(Offer());
    }
}
