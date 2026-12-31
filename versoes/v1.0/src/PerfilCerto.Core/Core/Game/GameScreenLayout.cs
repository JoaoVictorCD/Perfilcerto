using System;
using System.Collections.Generic;

namespace PerfilCerto.Core;

/// <summary>As contas de desenho da tela do jogo: em que ponto do monitor ela fica e a linha do gráfico.</summary>
public static class GameScreenLayout
{
    public const int MarginPx = 12;
    /// <summary>O topo do gráfico: 50 ms é 20 FPS. Um engasgo maior encosta no topo.</summary>
    public const double GraphMaxMs = 50;

    /// <summary>Em pixels da tela. Um monitor à esquerda do principal tem posições negativas.</summary>
    public static (int X, int Y) Position((int Left, int Top, int Right, int Bottom) screen, int width, int height, string corner)
    {
        bool right = corner is GameScreenOptions.TopRight or GameScreenOptions.BottomRight;
        bool bottom = corner is GameScreenOptions.BottomLeft or GameScreenOptions.BottomRight;
        return (right ? screen.Right - width - MarginPx : screen.Left + MarginPx,
                bottom ? screen.Bottom - height - MarginPx : screen.Top + MarginPx);
    }

    /// <summary>Uma coluna por pixel, com o quadro mais demorado dela: um engasgo de um quadro só não some.</summary>
    public static (double X, double Y)[] Graph(IReadOnlyList<double> ms, double width, double height)
    {
        int columns = Math.Min(ms.Count, (int)width);
        var points = new (double, double)[columns];
        for (int c = 0; c < columns; c++)
        {
            double worst = 0;
            int end = (int)((long)(c + 1) * ms.Count / columns);
            for (int i = (int)((long)c * ms.Count / columns); i < end; i++) worst = Math.Max(worst, ms[i]);
            points[c] = (columns == 1 ? 0 : c * width / (columns - 1), height - Math.Min(worst, GraphMaxMs) / GraphMaxMs * height);
        }
        return points;
    }
}
