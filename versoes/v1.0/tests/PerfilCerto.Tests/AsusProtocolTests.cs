using System;
using System.Linq;
using PerfilCerto.Core;
using PerfilCerto.Hardware;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>O protocolo da BIOS ASUS precisa gerar exatamente os mesmos bytes da versão Python.</summary>
public class AsusProtocolTests
{
    private static string Hex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();

    [Fact]
    public void BuildCall_MatchesPython()
    {
        Assert.Equal("44455653080000007500120002000000", Hex(AsusAcpi.BuildCall(AsusAcpi.Devs, AsusAcpi.PerformanceMode, 2)));
        Assert.Equal("44535453080000009400120000000000", Hex(AsusAcpi.BuildCall(AsusAcpi.Dsts, AsusAcpi.TempCpu)));
    }

    [Fact]
    public void FanCurve_RoundTripAndCallBytes()
    {
        byte[] raw = { 30, 40, 50, 60, 70, 80, 90, 100, 0, 10, 20, 30, 45, 60, 75, 90 };
        var curve = AsusAcpi.DecodeFanCurve(raw)!;
        Assert.Equal(8, curve.Count);
        Assert.Equal(new[] { 40, 10 }, curve[1]);
        Assert.Equal(raw, AsusAcpi.EncodeFanCurve(curve));
        Assert.Equal("4445565314000000240011001e28323c46505a64000a141e2d3c4b5a",
                     Hex(AsusAcpi.BuildCallBytes(AsusAcpi.Devs, AsusAcpi.FanCurveCpu, raw)));
        Assert.Null(AsusAcpi.DecodeFanCurve(new byte[16]));
    }

    [Fact]
    public void FanCurve_TufF16FactoryCurveWithRepeatedTemps()
    {
        // lida no TUF F16 FX608JHR (CPU, Equilibrado): 70 °C aparece quatro vezes
        var curve = AsusAcpi.DecodeFanCurve(Convert.FromHexString("3C41454646464661050A0C10151B2464"))!;
        Assert.NotNull(curve);
        Assert.Equal(new[] { 70, 36 }, curve[6]);
        Assert.Equal(new[] { 97, 100 }, curve[7]);
        var (validated, notes) = Fans.Validate(curve, curve);
        Assert.Empty(notes);
        Assert.True(Fans.Interpolate(curve, 71) > 36);
        Assert.Throws<ArgumentException>(() => Fans.Validate(Enumerable.Repeat(new[] { 30, 0 }, 8).ToList(), null));
    }

    [Fact]
    public void Decoders()
    {
        Assert.Equal(2, AsusAcpi.FanModeArg(1));      // a BIOS troca Turbo e Silencioso na leitura
        Assert.Equal(1, AsusAcpi.FanModeArg(2));
        Assert.Equal(0, AsusAcpi.FanModeArg(0));
        Assert.Equal(-65536, AsusAcpi.DecodeGet(new byte[16]));
        Assert.Equal(2400, AsusAcpi.DecodeFanRpm(24));
        Assert.Null(AsusAcpi.DecodeFanRpm(-1));
        Assert.True(AsusAcpi.ExternalDisplayFromStatus(0x11));
        Assert.False(AsusAcpi.ExternalDisplayFromStatus(0x10));
        Assert.False(AsusAcpi.ExternalDisplayFromStatus(-1));
    }
}
