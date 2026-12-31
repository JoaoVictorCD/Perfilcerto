using PerfilCerto.Core;
using Xunit;

namespace PerfilCerto.Tests;

public sealed class TestedModelTests
{
    [Fact]
    public void OnlyTheFx608JhrMayWrite()
    {
        Assert.True(TestedModel.IsTested("FX608JHR.312", "ASUS TUF Gaming F16 FX608JHR_FX608JHR"));
        Assert.True(TestedModel.IsTested("FX608JHR.315", null));                  // BIOS nova do mesmo modelo
        Assert.True(TestedModel.IsTested(null, "ASUS TUF Gaming F16 FX608JHR"));
        Assert.False(TestedModel.IsTested("FA507NV.310", "ASUS TUF Gaming A15 FA507NV"));
        Assert.False(TestedModel.IsTested("GA403UV.304", "ROG Zephyrus G14"));
        Assert.False(TestedModel.IsTested(null, null));                           // sem como saber: só leitura
        Assert.Contains("FX608JHR", TestedModel.AsusBasicsText);
        Assert.Contains("FX608JHR", TestedModel.ReadOnlyText);
        // Vale em qualquer PC: o aviso só fica vazio onde tudo está liberado (o próprio FX608JHR)
        Assert.Equal(TestedModel.WritesAllowed, TestedModel.BlockedText.Length == 0);
    }

    [Fact]
    public void OtherAsusGetsOnlyFactoryProfilesAndOtherBrandsOnlyRead()
    {
        Assert.Equal(Access.Full, TestedModel.LevelFor("FX608JHR.312", null, "ASUSTeK COMPUTER INC.", null));
        Assert.Equal(Access.AsusBasics, TestedModel.LevelFor("FA507NV.310", "ASUS TUF Gaming A15", "ASUSTeK COMPUTER INC.", 10));
        Assert.Equal(Access.ReadOnly, TestedModel.LevelFor("1.20.0", "Legion 5", "LENOVO", 10));
        Assert.Equal(Access.ReadOnly, TestedModel.LevelFor(null, null, null, null));
        Assert.Contains("perfis de fábrica", TestedModel.AsusBasicsText);
        Assert.Contains("não é da ASUS", TestedModel.ReadOnlyText);
    }

    [Theory]
    [InlineData(3)]            // PC de mesa
    [InlineData(35)]           // mini PC
    [InlineData(null)]         // sem como saber
    public void AsusDesktopOnlyReads(int? enclosure) =>
        Assert.Equal(Access.ReadOnly, TestedModel.LevelFor("1805", "PRIME B550M-A", "ASUS", enclosure));
}
