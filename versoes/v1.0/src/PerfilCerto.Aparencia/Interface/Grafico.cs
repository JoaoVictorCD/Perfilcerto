using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MacShell
{
    // Grafico de linha com preenchimento em degrade (historico do ultimo minuto)
    class Grafico
    {
        public readonly Canvas Area;
        readonly System.Windows.Shapes.Polygon fundo;
        readonly System.Windows.Shapes.Polyline linha;
        readonly double largura, altura;

        public Grafico(Color cor, double largura, double altura)
        {
            this.largura = largura;
            this.altura = altura;
            var degrade = new LinearGradientBrush(Color.FromArgb(0x80, cor.R, cor.G, cor.B), Color.FromArgb(0x00, cor.R, cor.G, cor.B), 90);
            degrade.Freeze();
            var traco = new SolidColorBrush(cor);
            traco.Freeze();
            fundo = new System.Windows.Shapes.Polygon { Fill = degrade };
            linha = new System.Windows.Shapes.Polyline { Stroke = traco, StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
            Area = new Canvas { Width = largura, Height = altura, ClipToBounds = true, VerticalAlignment = VerticalAlignment.Bottom };
            Area.Children.Add(fundo);
            Area.Children.Add(linha);
        }

        public void Desenhar(List<double> h, int capacidade, double maximo)
        {
            if (h.Count == 0) return;
            var pts = new PointCollection(h.Count);
            double passo = largura / (capacidade - 1);
            double x0 = largura - passo * (h.Count - 1);
            for (int i = 0; i < h.Count; i++)
            {
                double y = altura - 1.5 - Math.Min(1, h[i] / Math.Max(maximo, 0.0001)) * (altura - 4);
                pts.Add(new Point(x0 + i * passo, y));
            }
            var area = new PointCollection(pts);
            area.Add(new Point(largura, altura));
            area.Add(new Point(x0, altura));
            pts.Freeze();
            area.Freeze();
            linha.Points = pts;
            fundo.Points = area;
        }
    }
}
