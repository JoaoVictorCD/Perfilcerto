using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using PerfilCerto.Core;
using PerfilCerto.Hardware;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>A placa trocada no meio de uma hibernação, e a busca que prendeu o Windows (30/12/2026, 20h39 a 21h29).</summary>
public class SleepGuardTests
{
    private static TimeSpan? Seconds(double? s) => s is double v ? TimeSpan.FromSeconds(v) : null;

    [Theory]
    [InlineData(null, null, true, false, false)]     // tampa aberta
    [InlineData(4.0, null, true, false, true)]       // o caso de 30/12/2026: 4 s depois de fechar
    [InlineData(4.0, null, true, true, true)]        // com monitor também: ainda está indo dormir
    [InlineData(600.0, null, true, false, true)]     // o Windows acordou sozinho, de tampa fechada
    [InlineData(600.0, null, true, true, false)]     // trabalhando no monitor, de tampa fechada
    [InlineData(4.0, null, false, false, false)]     // fechar a tampa não faz nada
    [InlineData(null, 1.0, true, false, true)]       // suspender pelo menu Iniciar
    [InlineData(null, 40.0, true, false, false)]     // o aviso da volta não chegou: não trava para sempre
    public void KnowsWhenTheNotebookIsAboutToSleep(double? lid, double? suspended, bool lidActs, bool otherScreen, bool expected) =>
        Assert.Equal(expected, SleepGuard.Soon(Seconds(lid), Seconds(suspended), () => lidActs, () => otherScreen));

    [Fact]
    public void WithTheLidOpenItAsksWindowsNothing() =>
        Assert.False(SleepGuard.Soon(null, null, () => throw new InvalidOperationException(), () => throw new InvalidOperationException()));

    [Fact]
    public void AGpuInErrorIsNotSearchedAgain()
    {
        int rescans = 0;
        Assert.False(GpuEco.CanInsist(() => 43, () => { rescans++; return RescanResult.Done; }, _ => { }));
        Assert.Equal(0, rescans);
    }

    [Fact]
    public void AnErrorOfAnInstantDoesNotCount()
    {
        var problems = new Queue<int?>([43, 0]);
        Assert.True(GpuEco.CanInsist(() => problems.Dequeue(), () => RescanResult.Done, _ => { }));
    }

    [Theory]
    [InlineData(RescanResult.Done, true)]
    [InlineData(RescanResult.Failed, true)]
    [InlineData(RescanResult.Stuck, false)]
    public void ASearchThatHangsEndsTheAttempts(RescanResult result, bool expected)
    {
        int rescans = 0;
        Assert.Equal(expected, GpuEco.CanInsist(() => null, () => { rescans++; return result; }, _ => { }));
        Assert.Equal(1, rescans);
    }

    [Fact]
    public void WhoArrivesDuringASearchWaitsForIt()
    {
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        RescanResult first = RescanResult.Failed;
        var other = new Thread(() => first = DeviceRescan.RunLimited(() => { started.Set(); release.Wait(); return true; }, TimeSpan.FromSeconds(20)));
        other.Start();
        Assert.True(started.Wait(TimeSpan.FromSeconds(10)));
        using var later = new Timer(_ => release.Set(), null, 200, Timeout.Infinite);
        bool second = false;
        Assert.Equal(RescanResult.Done, DeviceRescan.RunLimited(() => second = true, TimeSpan.FromSeconds(20)));   // ocupada não é presa
        Assert.False(second);
        Assert.True(other.Join(TimeSpan.FromSeconds(10)));
        Assert.Equal(RescanResult.Done, first);
    }

    [Fact]
    public void OnlyOneSearchAtATimeAndItNeverHoldsTheCaller()
    {
        using var release = new ManualResetEventSlim();
        using var left = new ManualResetEventSlim();
        Assert.Equal(RescanResult.Stuck, DeviceRescan.RunLimited(() => { release.Wait(); left.Set(); return true; }, TimeSpan.FromMilliseconds(50)));
        bool started = false;
        Assert.Equal(RescanResult.Stuck, DeviceRescan.RunLimited(() => started = true, TimeSpan.FromMilliseconds(50)));
        Assert.False(started);
        release.Set();
        Assert.True(left.Wait(TimeSpan.FromSeconds(10)));
        Assert.True(SpinWait.SpinUntil(() => DeviceRescan.RunLimited(() => true, TimeSpan.FromSeconds(10)) == RescanResult.Done,
                                       TimeSpan.FromSeconds(10)));      // terminou: a próxima pode
        Assert.Equal(RescanResult.Failed, DeviceRescan.RunLimited(() => false, TimeSpan.FromSeconds(10)));
    }

    [Theory]
    [InlineData(30, RescanResult.Stuck)]
    [InlineData(191, RescanResult.Failed)]           // o notebook dormiu no meio
    public void SleepingDuringTheSearchIsNotAHang(int seconds, RescanResult expected) =>
        Assert.Equal(expected, DeviceRescan.TimedOut(TimeSpan.FromSeconds(seconds), DeviceRescan.Limit));

    [Fact]
    public void AfterGivingUpNobodyOpensTheGpu()
    {
        int opened = 0;
        using var gpu = new GpuHolder(() => { opened++; return null; });
        gpu.Release();
        gpu.GiveUp();
        Assert.True(gpu.Hung);
        Assert.False(gpu.Parked);
        Assert.Null(gpu.Get());
        Assert.Null(gpu.Acquire([0]));
        Assert.False(GpuEco.Recover(gpu));
        Assert.Equal(0, opened);
        Assert.False(GpuEco.Working);
    }

    [Fact]
    public void GivingUpIsRememberedOnce()
    {
        int saved = 0;
        using var gpu = new GpuHolder(() => null) { GaveUp = () => saved++ };
        gpu.GiveUp();
        gpu.GiveUp();
        Assert.Equal(1, saved);
        using var reopened = new GpuHolder(() => throw new InvalidOperationException("não pode abrir"), hung: true);
        Assert.Null(reopened.Get());
        Assert.Null(reopened.Acquire([0]));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(50, true)]
    [InlineData(-40, false)]                         // desistiu, e o Windows reiniciou logo em seguida
    [InlineData(-1800, false)]
    [InlineData(7200, false)]                        // o relógio foi atrasado
    public void GivingUpLastsUntilWindowsRestarts(int? secondsAfterBoot, bool expected)
    {
        var boot = new DateTime(2026, 12, 30, 23, 0, 0, DateTimeKind.Utc);
        Assert.Equal(expected, StuckGpu.StillGivenUp(secondsAfterBoot is int s ? boot.AddSeconds(s) : null, boot, boot.AddHours(1)));
    }

    [Fact]
    public void ASearchThatHangsDoesNotCondemnAGoodGpu()
    {
        int opened = 0, rescans = 0;
        using var gpu = new GpuHolder(() => { opened++; return null; });
        gpu.Search(() => null, () => { rescans++; return RescanResult.Stuck; });      // o driver sendo atualizado, por exemplo
        Assert.False(gpu.Hung);
        Assert.Null(gpu.Get());
        Assert.Equal(1, opened);                     // continua tentando abrir
        gpu.Search(() => 43, () => { rescans++; return RescanResult.Done; });
        Assert.Equal(1, rescans);
    }

    [Fact]
    public void TheConfigKeepsWhenItGaveUp()
    {
        var at = new DateTime(2026, 12, 30, 23, 0, 0, DateTimeKind.Utc);
        string file = Path.Combine(Path.GetTempPath(), $"perfilcerto-{Guid.NewGuid():N}.json");
        try
        {
            var cfg = Config.Load(file);
            Assert.Null(cfg.GpuGaveUpAt);
            cfg.GpuGaveUpAt = at;
            Assert.Null(cfg.TrySave());
            Assert.Equal(at, Config.Load(file).GpuGaveUpAt);
            Assert.Equal(DateTimeKind.Utc, Config.Load(file).GpuGaveUpAt!.Value.Kind);
        }
        finally { File.Delete(file); }
    }

    [Theory]
    [InlineData(43, 43, true)]                       // 15h08: o Eco foi pedido com ela assim
    [InlineData(43, 0, false)]
    [InlineData(0, 43, false)]
    [InlineData(null, 43, false)]
    public void EcoIsNotAskedWithTheGpuInError(int? first, int? second, bool expected)
    {
        var problems = new Queue<int?>([first, second]);
        Assert.Equal(expected, GpuEco.FailedInWindows(() => problems.Dequeue(), _ => { }));
    }

    [Fact]
    public void AProfileThatWaitsForTheLidIsNotCalledActive()
    {
        var r = SwitchResult.WaitForLid(ProfileNames.Equilibrado);
        Assert.True(r.Postponed);
        Assert.False(r.Applied);
        Assert.Contains("não foi ativado", r.Describe());
    }

    [Fact]
    public void TheTextFitsTheWindowsBalloon() => Assert.True(StuckGpu.HungText.Length <= 250);

    [Fact]
    public void AskingWhatTheLidDoesNeverThrows()
    {
        Hibernation.LidActs(onAc: true);
        Hibernation.LidActs(onAc: false);
    }
}
