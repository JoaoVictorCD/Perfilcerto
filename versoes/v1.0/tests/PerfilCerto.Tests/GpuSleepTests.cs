using System;
using System.Threading;
using PerfilCerto.Core;
using PerfilCerto.Hardware;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>A placa NVIDIA dormindo não pode ser acordada pelas leituras do PerfilCerto.</summary>
public class GpuSleepTests
{
    private readonly GpuLoadReader _reader = new();
    private int _reads;

    private (int? Util, int? Clock, double? Power) Read(bool asleep, bool driverAnswers = true, int value = 50, int delayMs = 0) =>
        _reader.Read(asleep, driverAnswers, () => { _reads++; Thread.Sleep(delayMs); return value; },
                     () => { _reads++; return value; }, () => { _reads++; return value; }, (_, _) => { });

    [Fact]
    public void ASleepingGpuIsNotAsked()
    {
        Assert.Equal((0, 0, null), Read(asleep: true));
        Assert.Equal(0, _reads);
    }

    [Fact]
    public void AnAwakeGpuIsAskedEveryTime()
    {
        Read(asleep: false);
        Assert.Equal((70, 70, 70.0), Read(asleep: false, value: 70));
        Assert.Equal(6, _reads);
    }

    [Fact]
    public void ASilentDriverIsNotShownAsIdle()
    {
        Assert.Equal((null, null, null), Read(asleep: true, driverAnswers: false));
        Assert.Equal(0, _reads);
    }

    [Fact]
    public void AfterSleepingTheOldValueIsNotRepeated()
    {
        Read(asleep: false, value: 3, delayMs: 200);                    // demorou: o uso só seria relido em 20 s
        Assert.Equal(3, Read(asleep: false, value: 90).Util);
        Read(asleep: true);
        Assert.Equal(90, Read(asleep: false, value: 90).Util);
    }

    [Theory]
    [InlineData(0, false)]                              // o Windows não sabe
    [InlineData(1, false)]                              // D0, acordada
    [InlineData(2, true)]
    [InlineData(4, true)]                               // D3, dormindo
    [InlineData(5, false)]
    public void ReadsTheDevicePowerState(int state, bool asleep)
    {
        var data = new byte[56];                        // CM_POWER_DATA: tamanho e, em seguida, o estado
        BitConverter.GetBytes(56).CopyTo(data, 0);
        BitConverter.GetBytes(state).CopyTo(data, 4);
        Assert.Equal(asleep, NvidiaDevice.AsleepIn(data));
    }

    [Fact]
    public void ACutPowerAnswerIsNotSleep() => Assert.False(NvidiaDevice.AsleepIn(new byte[] { 56, 0, 0, 0, 4 }));

    [Fact]
    public void AskingIfTheGpuSleepsNeverThrows() => NvidiaDevice.IsAsleep();
}
