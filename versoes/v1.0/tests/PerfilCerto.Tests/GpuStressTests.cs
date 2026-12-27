using PerfilCerto.Hardware;
using Xunit;

namespace PerfilCerto.Tests;

public class GpuStressTests
{
    private const ulong Mb = 1024 * 1024;

    [Theory]
    [InlineData(7000, 2048, 512)]          // bastante memória livre: vale o máximo de cada teste
    [InlineData(500, 300, 300)]            // pouca: 60% da livre
    public void TheQuickTestTakesLessOfTheCard(ulong freeMb, ulong fullMb, ulong quickMb)
    {
        Assert.Equal(fullMb * Mb, GpuStress.MemBytes(freeMb * Mb, GpuStress.FullMemBytes));
        Assert.Equal(quickMb * Mb, GpuStress.MemBytes(freeMb * Mb, GpuStress.QuickMemBytes));
    }

    [Fact]
    public void TheSizeIsAlwaysWholeNumbersOf4Bytes() => Assert.Equal(0UL, GpuStress.MemBytes(1001, GpuStress.FullMemBytes) % 4);
}
