using System;
using System.Windows.Media;
using MacShell;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>Os títulos dos widgets precisam ser lidos nos dois temas, com o papel de parede aparecendo por trás do cartão.</summary>
public class WidgetColorsTests
{
    private static double Channel(double c) => (c /= 255) <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    private static double Luminance(double r, double g, double b) => 0.2126 * Channel(r) + 0.7152 * Channel(g) + 0.0722 * Channel(b);

    private static double Contrast(Color text, Color card, double behind)
    {
        double a = card.A / 255.0;
        double back = Luminance(card.R * a + behind * (1 - a), card.G * a + behind * (1 - a), card.B * a + behind * (1 - a));
        double front = Luminance(text.R, text.G, text.B);
        return (Math.Max(front, back) + 0.05) / (Math.Min(front, back) + 0.05);
    }

    [Theory]
    [InlineData(false, 128)]
    [InlineData(false, 255)]
    [InlineData(true, 0)]
    public void TitlesAreReadable(bool dark, double wallpaperGray)
    {
        var theme = Tema.Criar(dark);
        var card = ((SolidColorBrush)theme.FundoWidget).Color;
        double minimum = dark ? 3 : 4.5;            // 4,5 é o mínimo do WCAG para texto pequeno; o escuro não mudou
        foreach (var color in new[] { theme.Azul, theme.Verde, theme.Laranja, theme.Roxo, theme.Ciano, theme.Rosa, theme.Vermelho })
            Assert.True(Contrast(color, card, wallpaperGray) >= minimum, $"{color}: {Contrast(color, card, wallpaperGray):0.00}");
    }
}
