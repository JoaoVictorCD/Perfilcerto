using System.Linq;
using PerfilCerto.Core;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>Personalização, parte Recursos: filtros e busca dos cartões.</summary>
public class FeatureCatalogTests
{
    private static string[] Keys(string filter, string? search = null, params string[] installed) =>
        FeatureCatalog.Find(filter, search, installed.Contains).Select(c => c.Key).ToArray();

    [Fact]
    public void EveryMacFeatureAndTheGameScreenHaveOneCard()
    {
        Assert.Equal(MacShellFeatures.All.Select(f => f.Key).Append(FeatureCatalog.Game), Keys(FeatureCatalog.AllCards));
        Assert.Equal(FeatureCatalog.All.Length, FeatureCatalog.All.Select(c => c.Key).Distinct().Count());
        Assert.All(FeatureCatalog.All, c => Assert.Contains(c.Group, FeatureCatalog.Filters));
    }

    [Fact]
    public void FiltersByGroupAndByWhatIsInstalled()
    {
        Assert.Equal(new[] { FeatureCatalog.Game }, Keys(FeatureCatalog.Games));
        Assert.Equal(new[] { MacShellFeatures.Widgets }, Keys(FeatureCatalog.InstalledCards, null, MacShellFeatures.Widgets));
        Assert.Empty(Keys(FeatureCatalog.InstalledCards));
    }

    [Theory]
    [InlineData("video", MacShellFeatures.Video)]          // sem acento
    [InlineData("  ALT+ESPACO ", MacShellFeatures.Bar)]
    [InlineData("fps jogo", FeatureCatalog.Game)]           // todas as palavras, em qualquer ordem
    public void SearchIgnoresAccentsCaseAndSpaces(string search, string expected) =>
        Assert.Contains(expected, Keys(FeatureCatalog.AllCards, search));

    [Fact]
    public void SearchWithoutMatchIsEmptyAndBlankShowsAll()
    {
        Assert.Empty(Keys(FeatureCatalog.AllCards, "xyz"));
        Assert.Empty(Keys(FeatureCatalog.Games, "dock"));
        Assert.Equal(FeatureCatalog.All.Length, Keys(FeatureCatalog.AllCards, "   ").Length);
    }
}
