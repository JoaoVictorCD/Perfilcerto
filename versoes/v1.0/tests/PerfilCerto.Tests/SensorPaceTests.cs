using System;
using PerfilCerto.Core;
using Xunit;

namespace PerfilCerto.Tests;

public class SensorPaceTests
{
    [Theory]
    [InlineData(true, 1.0, true)]
    [InlineData(true, 0.9, true)]           // o relógio da janela adianta um pouco
    [InlineData(true, 0.2, false)]
    [InlineData(false, 1.0, false)]
    [InlineData(false, 3.0, false)]
    [InlineData(false, 4.0, true)]
    [InlineData(false, -30.0, true)]        // relógio do Windows atrasado: não fica parado
    public void ReadsSlowerOutOfSight(bool monitorInView, double seconds, bool due) =>
        Assert.Equal(due, SensorPace.Due(monitorInView, TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void ChartFollowsTheTimeOfEachReading()
    {
        Assert.Equal(238, SensorPace.ChartX(TimeSpan.Zero, 238));
        Assert.Equal(230, SensorPace.ChartX(TimeSpan.FromSeconds(4), 238), 6);
        Assert.Equal(0, SensorPace.ChartX(SensorPace.ChartSpan, 238), 6);
    }
}
