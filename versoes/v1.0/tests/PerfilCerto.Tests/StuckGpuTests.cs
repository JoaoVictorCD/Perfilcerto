using System;
using PerfilCerto.Core;
using PerfilCerto.Hardware;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>A placa NVIDIA travada, que gasta bateria com a tampa fechada (30/12/2026).</summary>
public class StuckGpuTests
{
    private static readonly DateTime Now = new(2026, 12, 30, 15, 0, 0, DateTimeKind.Utc);

    private static StuckGpu Seen(int times)
    {
        var gpu = new StuckGpu();
        for (int i = 0; i < times; i++) gpu.Observe(GpuPresence.Failed, Now + i * StuckGpu.CheckGap);
        return gpu;
    }

    [Theory]
    [InlineData(true, null, true, GpuPresence.Fine)]        // Eco de verdade: saiu do Windows
    [InlineData(true, 43, true, GpuPresence.StillThere)]    // o caso de 30/12/2026
    [InlineData(true, 0, true, GpuPresence.StillThere)]
    [InlineData(true, 0, false, GpuPresence.Fine)]          // outro programa religou a placa
    [InlineData(true, 22, true, GpuPresence.Fine)]          // desativada no Gerenciador de Dispositivos
    [InlineData(false, 0, false, GpuPresence.Fine)]
    [InlineData(false, 43, false, GpuPresence.Failed)]
    [InlineData(false, 28, false, GpuPresence.Fine)]        // sem driver: a pessoa está mexendo nele
    [InlineData(false, 14, false, GpuPresence.Fine)]        // falta reiniciar
    [InlineData(false, null, false, GpuPresence.Fine)]      // notebook sem placa NVIDIA
    public void ChecksWindowsAndTheBios(bool parked, int? problem, bool ecoOn, GpuPresence expected) =>
        Assert.Equal(expected, StuckGpu.Judge(parked, problem, () => ecoOn));

    [Theory]
    [InlineData(null)]
    [InlineData(43)]
    public void AsksTheBiosOnlyWhenItMatters(int? problem) =>
        StuckGpu.Judge(true, problem, () => throw new InvalidOperationException("a BIOS pode levar 25 s"));

    [Fact]
    public void OneBadReadingDoesNotAlarm()
    {
        Assert.False(Seen(1).ShouldNotify(false, Now));
        Assert.True(Seen(2).ShouldNotify(false, Now));
    }

    [Fact]
    public void TwoReadingsTogetherCountAsOne()
    {
        var gpu = Seen(1);
        gpu.Observe(GpuPresence.Failed, Now + TimeSpan.FromSeconds(2));
        Assert.True(gpu.Suspected);
        Assert.False(gpu.Confirmed);
        gpu.Observe(GpuPresence.Failed, Now + StuckGpu.CheckGap);
        Assert.True(gpu.Confirmed);
    }

    [Fact]
    public void RepeatsOnlyOnBattery()
    {
        var gpu = Seen(2);
        gpu.MarkNotified(false, Now);
        Assert.False(gpu.ShouldNotify(false, Now + StuckGpu.RepeatOnBattery - TimeSpan.FromSeconds(1)));
        Assert.True(gpu.ShouldNotify(false, Now + StuckGpu.RepeatOnBattery));
        Assert.False(gpu.ShouldNotify(true, Now + StuckGpu.RepeatOnBattery));
        Assert.False(gpu.ShouldNotify(null, Now + StuckGpu.RepeatOnBattery));
    }

    [Fact]
    public void UnpluggingWarnsAgainRightAway()
    {
        var gpu = Seen(2);
        gpu.MarkNotified(true, Now);
        Assert.False(gpu.ShouldNotify(true, Now + TimeSpan.FromMinutes(3)));
        Assert.True(gpu.ShouldNotify(false, Now + TimeSpan.FromMinutes(3)));
    }

    [Fact]
    public void RecoveringStartsOver()
    {
        var gpu = Seen(2);
        gpu.MarkNotified(true, Now);
        gpu.Observe(GpuPresence.Fine, Now);
        Assert.False(gpu.Suspected);
        gpu.Observe(GpuPresence.Failed, Now);
        gpu.Observe(GpuPresence.Failed, Now + StuckGpu.CheckGap);
        Assert.True(gpu.ShouldNotify(true, Now));           // travou outra vez: avisa de novo
    }

    [Theory]
    [InlineData(43, false, false, true, false, true)]       // travou no meio da troca de perfil: ninguém tinha visto
    [InlineData(43, true, false, true, false, true)]
    [InlineData(0, true, false, true, false, true)]         // Eco ligado e a placa continua
    [InlineData(0, false, false, true, false, false)]       // placa boa, ou o Eco ainda desligando
    [InlineData(null, true, false, true, false, false)]     // saiu nesse meio-tempo
    [InlineData(43, false, false, false, false, false)]     // a tampa não suspende: escolha da pessoa
    [InlineData(43, false, true, true, false, true)]        // na tomada: pode sair dela depois, já suspenso
    [InlineData(43, false, true, true, true, false)]        // trabalhando em outra tela
    [InlineData(43, false, false, true, true, true)]
    [InlineData(43, false, null, true, false, true)]
    public void HibernatesOnlyWhenTheLidWouldLeaveItHot(int? problem, bool wasStillThere, bool? onAc, bool lidSleeps,
                                                        bool otherScreen, bool expected) =>
        Assert.Equal(expected, StuckGpu.ShouldHibernate(problem, wasStillThere, onAc, lidSleeps, otherScreen));

    [Theory]
    [InlineData(0, true, true)]
    [InlineData(5, true, true)]
    [InlineData(6, true, false)]                            // o Windows congelou o programa no meio
    [InlineData(2300, true, false)]
    [InlineData(1, false, false)]                           // a pessoa já abriu a tampa
    [InlineData(-10, true, false)]                          // o relógio foi acertado
    public void ALateRequestIsDropped(int seconds, bool lidClosed, bool expected) =>
        Assert.Equal(expected, StuckGpu.StillWanted(Now, Now + TimeSpan.FromSeconds(seconds), lidClosed));

    [Fact]
    public void TheNoticeFitsTheWindowsBalloon() => Assert.True((StuckGpu.NotifyText + StuckGpu.NoHibernationText).Length <= 250);

    [Fact]
    public void WaitsForTheGpuToLeaveWindows()
    {
        int reads = 0;
        Assert.True(GpuEco.LeftWindows(() => ++reads < 3 ? 0 : null, 5, _ => { }));
        Assert.Equal(3, reads);
        reads = 0;
        Assert.False(GpuEco.LeftWindows(() => { reads++; return 43; }, 5, _ => { }));
        Assert.Equal(5, reads);                             // tem limite
    }

    [Fact]
    public void AskingWindowsNeverThrows()
    {
        Hibernation.Allowed();
        Hibernation.LidSleeps(onAc: true);
        Hibernation.LidSleeps(onAc: false);
    }
}
