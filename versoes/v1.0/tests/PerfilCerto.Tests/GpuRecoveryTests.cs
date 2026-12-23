using System;
using PerfilCerto.Core;
using PerfilCerto.Hardware;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>A placa NVIDIA que volta do modo Eco sem responder.</summary>
public class GpuRecoveryTests
{
    [Theory]
    [InlineData(0, GpuRestart.Done)]
    [InlineData(3010, GpuRestart.RebootNeeded)]
    [InlineData(1641, GpuRestart.RebootNeeded)]
    [InlineData(-1, GpuRestart.Failed)]
    [InlineData(5, GpuRestart.Failed)]
    public void ReadsThePnputilExitCode(int code, GpuRestart expected) => Assert.Equal(expected, NvidiaDevice.ResultOf(code));

    [Fact]
    public void OnlyNvidiaPciDevicesCount()
    {
        Assert.True(NvidiaDevice.IsNvidia(@"PCI\VEN_10DE&DEV_2D98&SUBSYS_00000000&REV_A1\4&1&0&0008"));
        Assert.False(NvidiaDevice.IsNvidia(@"PCI\VEN_8086&DEV_A788&SUBSYS_00000000&REV_04\3&1&0&10"));
        Assert.False(NvidiaDevice.IsNvidia(@"USB\VID_10DE&PID_0001\1"));
    }

    [Fact]
    public void ListingTheDeviceNeverThrows() => NvidiaDevice.Find();

    [Fact]
    public void ExplainsTheNvmlCode()
    {
        Assert.Equal("nvmlInit_v2 falhou com código NVML 4: sem permissão para falar com o driver",
            new NvmlException("nvmlInit_v2", 4).Message);
        Assert.Equal("x falhou com código NVML 3", new NvmlException("x", 3).Message);
    }

    [Fact]
    public void AGpuTurnedOffByEcoIsNotAFailure()
    {
        using var gpu = new GpuHolder(() => null);
        Assert.Null(gpu.FailingFor);
        Assert.Null(gpu.Get());
        Assert.NotNull(gpu.FailingFor);
        gpu.RestartFailed = true;
        gpu.Release();                                  // modo Eco
        Assert.Null(gpu.FailingFor);
        Assert.False(gpu.RestartFailed);
    }
}
