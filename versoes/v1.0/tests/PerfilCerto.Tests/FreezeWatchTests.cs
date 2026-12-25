using System.Diagnostics;
using System.Threading;
using PerfilCerto.Core;
using Xunit;

namespace PerfilCerto.Tests;

public class FreezeWatchTests
{
    [Fact]
    public void WaitingUsesAlmostNoProcessor()
    {
        var watch = new FreezeWatch();
        watch.Restart();
        Thread.Sleep(300);
        var lap = watch.Restart();
        Assert.True(lap.GapMs >= 250, $"intervalo {lap.GapMs}");
        Assert.NotNull(lap.CpuMs);
        Assert.StartsWith("esperando", FreezeWatch.Describe(lap));
    }

    [Fact]
    public void WorkCountsAsProcessorTime()
    {
        var watch = new FreezeWatch();
        watch.Restart();
        // Até a própria thread gastar o tempo: num PC ocupado o relógio de parede não serve de medida.
        double cpu = 0;
        var limit = Stopwatch.StartNew();
        while (cpu < 100 && limit.Elapsed.TotalSeconds < 20)
        {
            Thread.SpinWait(200_000);
            cpu += watch.Restart().CpuMs ?? 0;
        }
        Assert.True(cpu >= 100, $"processador {cpu}");
    }

    [Theory]
    [InlineData(1000, 900.0, "trabalhando")]
    [InlineData(1000, 100.0, "esperando")]
    [InlineData(1000, null, "sem dado")]
    public void DescribeTellsWorkFromWaiting(double gap, double? cpu, string start) =>
        Assert.StartsWith(start, FreezeWatch.Describe(new FreezeWatch.Lap(gap, cpu, 0)));
}
