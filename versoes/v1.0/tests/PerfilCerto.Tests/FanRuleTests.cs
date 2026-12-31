using System;
using System.Collections.Generic;
using PerfilCerto.Core;
using Xunit;

namespace PerfilCerto.Tests;

public class FanRuleTests
{
    private static readonly List<int[]> Floor = new()
    {
        new[] { 30, 0 }, new[] { 40, 10 }, new[] { 50, 20 }, new[] { 60, 30 },
        new[] { 70, 45 }, new[] { 80, 60 }, new[] { 90, 75 }, new[] { 100, 90 },
    };

    [Fact]
    public void FloorAndMonotonic()
    {
        var user = new List<int[]>
        {
            new[] { 30, 0 }, new[] { 40, 0 }, new[] { 50, 0 }, new[] { 60, 50 },
            new[] { 70, 40 }, new[] { 80, 40 }, new[] { 90, 100 }, new[] { 100, 100 },
        };
        var (pts, notes) = Fans.Validate(user, Floor);
        Assert.Equal(new[] { 40, 10 }, pts[1]);     // levantado ao piso do Silencioso
        Assert.Equal(new[] { 70, 50 }, pts[4]);     // não pode descer
        Assert.Equal(new[] { 80, 60 }, pts[5]);
        Assert.NotEmpty(notes);
    }

    [Fact]
    public void RejectsBadCurves()
    {
        var flat = new List<int[]>();
        for (int i = 0; i < 8; i++) flat.Add(new[] { 30, 0 });
        Assert.Throws<ArgumentException>(() => Fans.Validate(flat, Floor));
        Assert.Throws<ArgumentException>(() => Fans.Validate(flat.GetRange(0, 7), Floor));
    }

    [Fact]
    public void Interpolates() => Assert.Equal(52.5, Fans.Interpolate(Floor, 75));
}
