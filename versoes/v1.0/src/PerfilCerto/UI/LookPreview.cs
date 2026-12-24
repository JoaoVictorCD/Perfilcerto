using System.Windows;
using System.Windows.Controls;

namespace PerfilCerto.App.UI;

/// <summary>
/// Miniatura de um visual (aba Personalização): a janela em tamanho pequeno, com as cores e os cantos dele.
/// É desenho simples, sem imagem guardada: se a paleta mudar em Appearance, a miniatura acompanha.
/// </summary>
internal static class LookPreview
{
    private const double Width = 132, Height = 82, HeaderHeight = 12, SideWidth = 34;
    // A miniatura é bem menor que a janela: os cantos encolhem junto para manter a proporção.
    private const double RadiusScale = 0.4;

    public static FrameworkElement Build(Appearance.Look look)
    {
        var window = new Grid { Width = Width, Height = Height, Background = Appearance.BrushOf(look, "Bg") };
        window.RowDefinitions.Add(new RowDefinition { Height = new GridLength(HeaderHeight) });
        window.RowDefinitions.Add(new RowDefinition());
        window.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SideWidth) });
        window.ColumnDefinitions.Add(new ColumnDefinition());

        var header = new Border
        {
            Background = Appearance.BrushOf(look, "Side"), BorderBrush = Appearance.BrushOf(look, "Line"),
            BorderThickness = new Thickness(0, 0, 0, 1), Child = Bar(look, "Accent", 22, new Thickness(6, 0, 0, 0)),
        };
        Grid.SetColumnSpan(header, 2);

        var tabs = new StackPanel();
        tabs.Children.Add(ActiveTab(look));
        for (int i = 0; i < 3; i++) tabs.Children.Add(Bar(look, "Dim", 18, new Thickness(7, 7, 0, 0)));
        var side = new Border
        {
            Background = Appearance.BrushOf(look, "Side"), BorderBrush = Appearance.BrushOf(look, "Line"),
            BorderThickness = new Thickness(0, 0, 1, 0), Child = tabs,
        };
        Grid.SetRow(side, 1);

        var lines = new StackPanel { Margin = new Thickness(8, 7, 8, 0) };
        lines.Children.Add(Bar(look, "Text", 44, new Thickness(0)));
        lines.Children.Add(Bar(look, "Dim", 62, new Thickness(0, 6, 0, 0)));
        lines.Children.Add(new Border
        {
            Width = 30, Height = 11, Margin = new Thickness(0, 9, 0, 0), HorizontalAlignment = HorizontalAlignment.Left,
            Background = Appearance.BrushOf(look, "Accent"), CornerRadius = new CornerRadius(look.BtnRadius * RadiusScale),
        });
        var panel = new Border
        {
            Margin = new Thickness(7), Child = lines, Background = Appearance.BrushOf(look, "Panel"),
            BorderBrush = Appearance.BrushOf(look, "Line2"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(look.PanelRadius * RadiusScale),
        };
        Grid.SetRow(panel, 1);
        Grid.SetColumn(panel, 1);

        window.Children.Add(header);
        window.Children.Add(side);
        window.Children.Add(panel);
        return window;
    }

    /// <summary>A aba escolhida, como na janela: com cantos retos, ganha a barra lateral.</summary>
    private static Border ActiveTab(Appearance.Look look) => new()
    {
        Height = 11, Margin = look.Rounded ? new Thickness(3, 5, 3, 0) : new Thickness(0, 5, 0, 0),
        Background = Appearance.BrushOf(look, "NavOn"), BorderBrush = Appearance.BrushOf(look, "Accent"),
        BorderThickness = look.Rounded ? new Thickness(0) : new Thickness(2, 0, 0, 0),
        CornerRadius = new CornerRadius(look.BtnRadius * RadiusScale),
        Child = Bar(look, "NavOnText", 18, new Thickness(4, 0, 0, 0)),
    };

    /// <summary>Um traço no lugar de um texto.</summary>
    private static Border Bar(Appearance.Look look, string color, double width, Thickness margin) => new()
    {
        Width = width, Height = 3, Margin = margin, Background = Appearance.BrushOf(look, color),
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
    };
}
