using PerfilCerto.Core;
using Xunit;

namespace PerfilCerto.Tests;

public class HeatTests
{
    [Theory]
    [InlineData(null, HeatLevel.Normal)]
    [InlineData(84, HeatLevel.Normal)]
    [InlineData(85, HeatLevel.Warm)]
    [InlineData(94, HeatLevel.Warm)]
    [InlineData(95, HeatLevel.Hot)]
    public void CpuTemperatureChangesColorAtTheLimits(int? tempC, HeatLevel expected) =>
        Assert.Equal(expected, Heat.Cpu(tempC));

    [Theory]
    [InlineData(null, HeatLevel.Normal)]
    [InlineData(79, HeatLevel.Normal)]
    [InlineData(80, HeatLevel.Warm)]
    [InlineData(86, HeatLevel.Warm)]
    [InlineData(87, HeatLevel.Hot)]
    public void GpuTemperatureChangesColorAtTheLimits(int? tempC, HeatLevel expected) =>
        Assert.Equal(expected, Heat.Gpu(tempC));
}
