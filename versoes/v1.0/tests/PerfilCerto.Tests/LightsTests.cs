using PerfilCerto.Hardware;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>Personalização, Luzes: o que a tela diz sobre cada aparelho, sem ler o Windows.</summary>
public class LightsTests
{
    [Theory]
    [InlineData(true, true, 100, "LIGADO NO WINDOWS · 100%")]
    [InlineData(true, true, null, "LIGADO NO WINDOWS")]
    [InlineData(true, false, 100, "DESLIGADO NO WINDOWS")]
    [InlineData(false, true, 100, "OPÇÃO GERAL DESLIGADA")]      // não se sabe o que vale aqui: diz só o que está anotado
    [InlineData(null, true, 100, "SEM DADO")]
    [InlineData(true, null, 100, "SEM DADO")]
    public void TheStateIsNeverGuessed(bool? enabled, bool? on, int? brightness, string expected) =>
        Assert.Equal(expected, Lights.Describe(enabled, new Lights.Device("Mouse", on, brightness)));

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(2, null)]
    [InlineData("1", null)]
    [InlineData(null, null)]
    public void AnUnexpectedValueIsNoData(object? value, bool? expected) => Assert.Equal(expected, Lights.OnOff(value));

    [Theory]
    [InlineData(0, 0)]
    [InlineData(100, 100)]
    [InlineData(101, null)]
    [InlineData(-1, null)]
    [InlineData(null, null)]
    public void BrightnessOutOfRangeIsNoData(object? value, int? expected) => Assert.Equal(expected, Lights.Percent(value));

    [Theory]
    [InlineData("MEU-PC", "Luz do próprio notebook")]       // o Windows dá às peças internas o nome do computador
    [InlineData("meu-pc", "Luz do próprio notebook")]
    [InlineData("Mouse X", "Mouse X")]
    [InlineData(" ", "Aparelho sem nome")]
    public void TheComputerNameIsNotShownAsADevice(string name, string expected) =>
        Assert.Equal(expected, Lights.DisplayName(name, "MEU-PC"));

    [Fact]
    public void TheSettingsKeyIsTheAddressWithoutThePrefix()
    {
        Assert.Equal("HID#TESTE&Col03#1#{guid}", Lights.KeyName(@"\\?\HID#TESTE&Col03#1#{guid}"));
        Assert.Equal("HID#TESTE", Lights.KeyName("HID#TESTE"));
    }
}
