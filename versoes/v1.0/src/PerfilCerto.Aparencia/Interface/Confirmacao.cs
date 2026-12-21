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
    // Janela de confirmacao no estilo do Mac, com contagem regressiva
    static class Confirmacao
    {
        static Window aberta;

        public static void Perguntar(Tema tema, string pergunta, string aviso, string textoBotao, Action confirmar)
        {
            if (aberta != null) { aberta.Activate(); return; }
            int segundos = 60;
            var w = new Window
            {
                Title = "MacShell",
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                Topmost = true,
                ShowInTaskbar = false,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = 0,
                Top = 0,
                Width = SystemParameters.PrimaryScreenWidth,
                Height = SystemParameters.PrimaryScreenHeight
            };
            var escurecer = new SolidColorBrush(Color.FromArgb(0x73, 0, 0, 0));
            escurecer.Freeze();
            var abertaEm = DateTime.Now;
            TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);

            var cartao = new Border
            {
                Width = 380,
                CornerRadius = new CornerRadius(16),
                Background = tema.FundoBusca,
                BorderBrush = tema.Borda,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(24, 22, 24, 18),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Effect = new DropShadowEffect { BlurRadius = 30, ShadowDepth = 6, Opacity = 0.4, Color = Colors.Black }
            };
            var pilha = new StackPanel();
            pilha.Children.Add(new TextBlock
            {
                Text = "\uE7E8",
                FontFamily = Estilo.FonteIcones,
                FontSize = 30,
                Foreground = tema.Texto,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 12)
            });
            pilha.Children.Add(new TextBlock
            {
                Text = pergunta,
                FontFamily = Estilo.Fonte,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = tema.Texto,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center
            });
            var txtAviso = new TextBlock
            {
                FontFamily = Estilo.Fonte,
                FontSize = 12.5,
                Foreground = tema.TextoFraco,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 6, 0, 18)
            };
            Action atualizarAviso = () => txtAviso.Text = aviso + " em " + segundos + " s";
            atualizarAviso();
            pilha.Children.Add(txtAviso);

            var botoes = new Grid();
            botoes.ColumnDefinitions.Add(new ColumnDefinition());
            botoes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            botoes.ColumnDefinitions.Add(new ColumnDefinition());
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };

            Action fechar = () => { timer.Stop(); w.Close(); };
            Action ok = () => { fechar(); confirmar(); };

            var cancelar = Botao("Cancelar", tema.Destaque, tema.Texto, fechar);
            var principal = Botao(textoBotao, tema.Selecao, Brushes.White, ok);
            Grid.SetColumn(principal, 2);
            botoes.Children.Add(cancelar);
            botoes.Children.Add(principal);
            pilha.Children.Add(botoes);
            cartao.Child = pilha;
            w.Content = new Grid { Background = escurecer, Children = { cartao } };

            timer.Tick += (s, e) =>
            {
                segundos--;
                if (segundos <= 0) ok();
                else atualizarAviso();
            };
            w.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { e.Handled = true; fechar(); }
                // O Enter so vale depois de 1 segundo, para nao confirmar sem querer
                else if (e.Key == Key.Enter) { e.Handled = true; if ((DateTime.Now - abertaEm).TotalSeconds >= 1) ok(); }
            };
            w.Closed += (s, e) => { timer.Stop(); aberta = null; };
            aberta = w;
            // Escurece o monitor onde esta o mouse, com o cartao no tamanho certo para a escala dele
            IntPtr monitor = Native.MonitorDoMouse();
            var mi = new Native.MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO));
            if (monitor != IntPtr.Zero && Native.GetMonitorInfo(monitor, ref mi))
            {
                double esc = JanelaUtil.Escala(w);
                double fator = Native.FatorDoMonitor(monitor, esc);
                var r = mi.rcMonitor;
                w.Left = r.left / esc;
                w.Top = r.top / esc;
                w.Width = (r.right - r.left) / esc;
                w.Height = (r.bottom - r.top) / esc;
                if (Math.Abs(fator - 1) > 0.01) cartao.LayoutTransform = new ScaleTransform(fator, fator);
            }
            w.Show();
            w.Activate();
            timer.Start();
        }

        static Border Botao(string texto, Brush fundo, Brush cor, Action clique)
        {
            var b = new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = fundo,
                Padding = new Thickness(0, 8, 0, 8),
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = texto,
                    FontFamily = Estilo.Fonte,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = cor,
                    HorizontalAlignment = HorizontalAlignment.Center
                }
            };
            b.MouseEnter += (s, e) => b.Opacity = 0.85;
            b.MouseLeave += (s, e) => b.Opacity = 1;
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; clique(); };
            return b;
        }
    }
}
