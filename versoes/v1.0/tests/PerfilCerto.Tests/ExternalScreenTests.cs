using PerfilCerto.Hardware;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>Monitor externo em uso: com ele, na tomada, fechar a tampa não quer dizer guardar o notebook.</summary>
public class ExternalScreenTests
{
    private const uint Internal = 0x80000000, Embedded = 11, Hdmi = 5, DisplayPort = 10, UsbDock = 16, Virtual = 17;

    [Theory]
    [InlineData(false)]                                 // nenhuma tela ativa
    [InlineData(false, Internal)]
    [InlineData(false, Embedded)]
    [InlineData(true, Hdmi)]                            // "Somente segunda tela"
    [InlineData(true, Internal, Hdmi)]                  // "Duplicar" ou "Estender"
    [InlineData(true, Embedded, DisplayPort)]
    [InlineData(true, UsbDock)]
    [InlineData(false, Internal, Virtual)]              // tela que só existe num programa: ninguém está olhando
    public void OnlyARealExternalScreenCounts(bool expected, params uint[] outputs) =>
        Assert.Equal(expected, ExternalScreen.AnyExternal(outputs));

    [Fact]
    public void AskingWindowsNeverThrows() => ExternalScreen.InUse();
}
