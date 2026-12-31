using System.Collections.Generic;
using System.Linq;
using PerfilCerto.Core;
using Xunit;

namespace PerfilCerto.Tests;

public sealed class BalancedFanCurveTests
{
    // Curvas de fábrica lidas da BIOS do FX608JHR (config.json, 17/12): 0 Equilibrado, 1 Turbo, 2 Silencioso.
    private static readonly List<int[]> SilentCpu = new() { new[] { 60, 1 }, new[] { 64, 5 }, new[] { 65, 12 }, new[] { 65, 21 }, new[] { 65, 27 }, new[] { 65, 27 }, new[] { 65, 27 }, new[] { 97, 100 } };
    private static readonly List<int[]> SilentGpu = new() { new[] { 60, 1 }, new[] { 64, 3 }, new[] { 65, 13 }, new[] { 65, 22 }, new[] { 65, 29 }, new[] { 65, 29 }, new[] { 65, 29 }, new[] { 97, 100 } };
    private static readonly List<int[]> TurboGpu = new() { new[] { 40, 13 }, new[] { 58, 22 }, new[] { 64, 38 }, new[] { 68, 45 }, new[] { 70, 68 }, new[] { 70, 86 }, new[] { 70, 98 }, new[] { 95, 100 } };

    [Fact]
    public void BalancedCurvesAreValidAboveSilentAndBelowTurbo()
    {
        foreach (var (curve, floor) in new[] { (Fans.BalancedCpu(), SilentCpu), (Fans.BalancedGpu(), SilentGpu) })
        {
            var (pts, notes) = Fans.Validate(curve, floor);
            Assert.Empty(notes);                                   // já acima do Silencioso e sem descer
            Assert.Equal(curve.Select(p => p[1]), pts.Select(p => p[1]));
        }
        foreach (int t in new[] { 75, 80, 85 })                    // onde a placa esquentava: bem mais forte que o Silencioso
            Assert.True(Fans.Interpolate(Fans.BalancedGpu(), t) >= Fans.Interpolate(SilentGpu, t) + 8, $"{t} °C");
        foreach (int t in new[] { 55, 60, 65, 70, 75, 80, 85 })    // e nunca mais forte que o Turbo
            Assert.True(Fans.Interpolate(Fans.BalancedGpu(), t) <= Fans.Interpolate(TurboGpu, t) + 0.01, $"{t} °C");
        Assert.True(Fans.Interpolate(Fans.BalancedGpu(), 55) <= 5); // parado, quase silencioso
    }
}
