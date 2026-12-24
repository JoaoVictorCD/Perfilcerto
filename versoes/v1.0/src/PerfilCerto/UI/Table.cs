using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace PerfilCerto.App.UI;

/// <summary>Linhas de tabela montadas no código (passos da otimização, diagnóstico, drivers),
/// com as cores do tema por referência: trocar o tema recolore as linhas já mostradas.</summary>
internal static class Table
{
    /// <summary>Uma célula. Width: proporção (estrela) ou pixels fixos se Pixels for verdadeiro.</summary>
    public sealed record Cell(string Text, double Width = 1, string Brush = "Dim", bool Mono = true,
                              bool Pixels = false, bool Bold = false, bool Wrap = false, string? Tip = null);

    public static Border Row(bool header, IReadOnlyList<Cell> cells, UIElement? action = null, double actionWidth = 92)
    {
        var g = new Grid();
        foreach (var c in cells)
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(c.Width, c.Pixels ? GridUnitType.Pixel : GridUnitType.Star) });
        if (action is not null) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(actionWidth) });
        for (int i = 0; i < cells.Count; i++)
        {
            var c = cells[i];
            var tb = new TextBlock
            {
                Text = c.Text, FontSize = header ? 10 : 12, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0), ToolTip = c.Tip,
                TextTrimming = c.Wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
                TextWrapping = c.Wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
                FontWeight = c.Bold ? FontWeights.Bold : FontWeights.Normal,
            };
            tb.SetResourceReference(TextElement.FontFamilyProperty, header || !c.Mono ? "Sans" : "Mono");
            tb.SetResourceReference(TextElement.ForegroundProperty, header ? "Faint" : c.Brush);
            Grid.SetColumn(tb, i);
            g.Children.Add(tb);
        }
        if (action is not null)
        {
            Grid.SetColumn(action, cells.Count);
            g.Children.Add(action);
        }
        var border = new Border
        {
            BorderThickness = new Thickness(0, header ? 0 : 1, 0, 0), Padding = new Thickness(14, 5, 14, 5), Child = g,
        };
        border.SetResourceReference(Border.BorderBrushProperty, "Line");
        return border;
    }

    /// <summary>Um trecho de texto com a cor do tema por referência.</summary>
    public static Run Run(string text, string brush)
    {
        var r = new Run(text);
        r.SetResourceReference(TextElement.ForegroundProperty, brush);
        return r;
    }
}
