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
    // Clique num icone do dock com 2+ janelas: miniaturas ao vivo de cada uma, para escolher qual abrir.
    // As miniaturas sao do proprio Windows (DWM): nao gastam nada a mais e se mexem junto com a janela.
    class SeletorJanelas
    {
        [StructLayout(LayoutKind.Sequential)]
        struct PropsMiniatura
        {
            public int dwFlags;
            public Native.RECT rcDestination;
            public Native.RECT rcSource;
            public byte opacity;
            public int fVisible;
            public int fSourceClientAreaOnly;
        }
        [StructLayout(LayoutKind.Sequential)] struct Tamanho { public int cx, cy; }
        [DllImport("dwmapi.dll")] static extern int DwmRegisterThumbnail(IntPtr destino, IntPtr origem, out IntPtr miniatura);
        [DllImport("dwmapi.dll")] static extern int DwmUnregisterThumbnail(IntPtr miniatura);
        [DllImport("dwmapi.dll")] static extern int DwmUpdateThumbnailProperties(IntPtr miniatura, ref PropsMiniatura p);
        [DllImport("dwmapi.dll")] static extern int DwmQueryThumbnailSourceSize(IntPtr miniatura, out Tamanho t);

        class Cartao
        {
            public IntPtr H;
            public Border Fundo, Area;
            public IntPtr Miniatura;
            public bool Minimizada;
        }

        static SeletorJanelas aberto;
        static FrameworkElement ultimaAncora;
        static DateTime fechouEm = DateTime.MinValue;

        readonly Window janela;
        readonly StackPanel conteudo;
        readonly WrapPanel grade;
        readonly TextBlock contagem;
        readonly FrameworkElement ancora;
        readonly IntPtr monitor;
        readonly Tema tema;
        readonly string nomeApp;
        readonly List<Cartao> cartoes = new List<Cartao>();
        readonly double largura, altura;   // area de cada miniatura
        IntPtr hJanela;
        int selecionado;
        bool fechando;

        // Clicar no mesmo icone com o seletor aberto fecha; em outro icone, troca
        public static void Alternar(FrameworkElement ancora, IntPtr monitor, Tema tema, string nomeApp, string caminhoIcone, List<IntPtr> hs)
        {
            if (aberto != null)
            {
                bool mesmo = aberto.ancora == ancora;
                aberto.Fechar();
                if (mesmo) return;
            }
            else if (ancora == ultimaAncora && (DateTime.Now - fechouEm).TotalMilliseconds < 400) return; // acabou de fechar por este clique
            try { aberto = new SeletorJanelas(ancora, monitor, tema, nomeApp, caminhoIcone, hs); }
            catch (Exception ex)
            {
                Programa.Log("Seletor de janelas: " + ex.Message);
                aberto = null;
                Janelas.Ciclar(hs);
            }
        }

        SeletorJanelas(FrameworkElement ancora, IntPtr monitor, Tema tema, string nomeApp, string caminhoIcone, List<IntPtr> hs)
        {
            this.ancora = ancora;
            this.monitor = monitor;
            this.tema = tema;
            this.nomeApp = nomeApp;
            IntPtr frente = Native.GetForegroundWindow();
            bool escuro = Cor(tema.Texto).R > 128;
            var corFundo = Cor(tema.FundoMenu);
            corFundo.A = 255;   // as miniaturas do Windows precisam de uma janela sem transparencia
            largura = hs.Count > 8 ? 160 : 200;
            altura = Math.Round(largura * 0.625);

            janela = new Window
            {
                Title = "MacShell Janelas",
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                SizeToContent = SizeToContent.WidthAndHeight,
                Background = new SolidColorBrush(corFundo),
                Left = -32000,
                Top = -32000,
                UseLayoutRounding = true
            };
            TextOptions.SetTextFormattingMode(janela, TextFormattingMode.Display);

            conteudo = new StackPanel { Margin = new Thickness(10, 10, 10, 8) };
            var cab = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 8, 6) };
            cab.Children.Add(new TextBlock { Text = nomeApp ?? "Janelas", FontFamily = Estilo.Fonte, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = tema.Texto });
            contagem = new TextBlock { FontFamily = Estilo.Fonte, FontSize = 12, Foreground = tema.TextoFraco, Margin = new Thickness(8, 0, 0, 0) };
            cab.Children.Add(contagem);
            conteudo.Children.Add(cab);
            grade = new WrapPanel { MaxWidth = 4 * (largura + 16) + 1 };
            conteudo.Children.Add(grade);
            janela.Content = conteudo;

            ImageSource icone = null;
            try { if (caminhoIcone != null) icone = Icones.Obter(caminhoIcone, 48); } catch { }
            var realce = new SolidColorBrush(escuro ? Color.FromArgb(0x1C, 255, 255, 255) : Color.FromArgb(0x14, 0, 0, 0));
            foreach (var h in hs) cartoes.Add(CriarCartao(h, h == frente, icone, realce));
            AtualizarContagem();
            // Comeca na proxima janela (a da frente ja esta aberta), como o Alt+Tab
            int iFrente = cartoes.FindIndex(c => c.H == frente);
            selecionado = iFrente >= 0 ? (iFrente + 1) % cartoes.Count : 0;
            MarcarSelecao();

            janela.SourceInitialized += (s, e) =>
            {
                IntPtr h = new WindowInteropHelper(janela).Handle;
                Native.SetWindowLong(h, -20, Native.GetWindowLong(h, -20) | 0x80);   // fora do Alt+Tab
                JanelaUtil.BordaDoWindows11(h, escuro);
            };
            janela.Deactivated += (s, e) => Fechar();   // clicou fora
            janela.PreviewKeyDown += AoTeclar;
            janela.Closed += (s, e) => SoltarMiniaturas();

            janela.Show();
            hJanela = new WindowInteropHelper(janela).Handle;
            double fator = Native.FatorDoMonitor(monitor, JanelaUtil.Escala(janela));
            if (Math.Abs(fator - 1) > 0.01) conteudo.LayoutTransform = new ScaleTransform(fator, fator);
            janela.UpdateLayout();
            Posicionar();
            janela.Activate();
            janela.Dispatcher.BeginInvoke(new Action(AtualizarMiniaturas), DispatcherPriority.Loaded);
        }

        static Color Cor(Brush b)
        {
            var s = b as SolidColorBrush;
            return s != null ? s.Color : Colors.Gray;
        }

        Cartao CriarCartao(IntPtr h, bool naFrente, ImageSource icone, Brush realce)
        {
            var c = new Cartao { H = h, Minimizada = Native.IsIconic(h) };
            c.Area = new Border
            {
                Width = largura, Height = altura, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(2),
                BorderBrush = Brushes.Transparent, Background = new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0))
            };
            if (c.Minimizada)
            {
                // O Windows nao desenha miniatura de janela minimizada: mostra o icone do app
                var min = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0.6 };
                if (icone != null) min.Children.Add(new Image { Source = icone, Width = 40, Height = 40 });
                min.Children.Add(new TextBlock { Text = "Minimizada", FontFamily = Estilo.Fonte, FontSize = 12, Foreground = tema.TextoFraco, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) });
                c.Area.Child = min;
            }

            // "Documentos – Explorador de Arquivos" vira "Documentos" (o nome do app ja esta no cabecalho)
            string completo = Native.Titulo(h);
            string titulo = DockJanela.TituloCurto(completo, nomeApp);
            if (string.IsNullOrEmpty(completo)) completo = titulo;
            var linha = new Grid { Margin = new Thickness(2, 6, 0, 0), Width = largura };
            linha.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            linha.ColumnDefinitions.Add(new ColumnDefinition());
            linha.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var ponto = new System.Windows.Shapes.Ellipse
            {
                Width = 6, Height = 6, Fill = tema.Selecao, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
                Visibility = naFrente ? Visibility.Visible : Visibility.Collapsed, ToolTip = "Janela na frente"
            };
            linha.Children.Add(ponto);
            var txt = new TextBlock { Text = titulo, FontFamily = Estilo.Fonte, FontSize = 12, Foreground = tema.Texto, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = completo };
            Grid.SetColumn(txt, 1);
            linha.Children.Add(txt);
            var fechar = new Border
            {
                Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = Brushes.Transparent, Margin = new Thickness(4, 0, 0, 0),
                Visibility = Visibility.Hidden, Cursor = Cursors.Hand, ToolTip = "Fechar esta janela",
                Child = new TextBlock { Text = "\uE711", FontFamily = Estilo.FonteIcones, FontSize = 10, Foreground = tema.Texto, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            fechar.MouseEnter += (s, e) => fechar.Background = tema.Destaque;
            fechar.MouseLeave += (s, e) => fechar.Background = Brushes.Transparent;
            fechar.MouseLeftButtonUp += (s, e) => { e.Handled = true; FecharJanela(c); };
            Grid.SetColumn(fechar, 2);
            linha.Children.Add(fechar);

            var pilha = new StackPanel();
            pilha.Children.Add(c.Area);
            pilha.Children.Add(linha);
            c.Fundo = new Border { Padding = new Thickness(6), CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Margin = new Thickness(2), Child = pilha, Cursor = Cursors.Hand };
            c.Fundo.MouseEnter += (s, e) => { c.Fundo.Background = realce; fechar.Visibility = Visibility.Visible; };
            c.Fundo.MouseLeave += (s, e) => { c.Fundo.Background = Brushes.Transparent; fechar.Visibility = Visibility.Hidden; };
            c.Fundo.MouseLeftButtonUp += (s, e) => { e.Handled = true; Ativar(c); };
            grade.Children.Add(c.Fundo);
            return c;
        }

        void AtualizarContagem()
        {
            contagem.Text = cartoes.Count + (cartoes.Count == 1 ? " janela" : " janelas");
        }

        void MarcarSelecao()
        {
            for (int i = 0; i < cartoes.Count; i++)
                cartoes[i].Area.BorderBrush = i == selecionado ? tema.Selecao : Brushes.Transparent;
        }

        // Logo acima do icone, centralizado nele e sem sair do monitor
        void Posicionar()
        {
            var mi = new Native.MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO));
            if (!Native.GetMonitorInfo(monitor, ref mi)) return;
            double esc = JanelaUtil.Escala(janela);
            Point a = ancora.PointToScreen(new Point(0, 0));
            Point b = ancora.PointToScreen(new Point(ancora.ActualWidth, 0));
            double largPx = janela.ActualWidth * esc, altPx = janela.ActualHeight * esc;
            double x = (a.X + b.X) / 2 - largPx / 2;
            double y = Math.Min(a.Y, b.Y) - altPx - 10 * esc;
            var r = mi.rcMonitor;
            x = Math.Max(r.left + 8, Math.Min(x, r.right - 8 - largPx));
            y = Math.Max(r.top + 8, y);
            janela.Left = x / esc;
            janela.Top = y / esc;
        }

        // Liga cada miniatura do Windows ao seu lugar no cartao (em pixels reais)
        void AtualizarMiniaturas()
        {
            if (fechando || hJanela == IntPtr.Zero) return;
            double esc = JanelaUtil.Escala(janela);
            foreach (var c in cartoes)
            {
                if (c.Minimizada) continue;
                if (c.Miniatura == IntPtr.Zero)
                {
                    IntPtr m;
                    if (DwmRegisterThumbnail(hJanela, c.H, out m) != 0) continue;
                    c.Miniatura = m;
                }
                Rect r = c.Area.TransformToAncestor(janela).TransformBounds(new Rect(0, 0, c.Area.ActualWidth, c.Area.ActualHeight));
                double borda = 4 * (r.Width / Math.Max(1, c.Area.ActualWidth));   // por dentro da borda de selecao
                double x0 = (r.Left + borda) * esc, y0 = (r.Top + borda) * esc;
                double w = (r.Width - 2 * borda) * esc, h = (r.Height - 2 * borda) * esc;
                Tamanho t;
                if (DwmQueryThumbnailSourceSize(c.Miniatura, out t) == 0 && t.cx > 0 && t.cy > 0)
                {
                    double k = Math.Min(w / t.cx, h / t.cy);
                    double nw = t.cx * k, nh = t.cy * k;
                    x0 += (w - nw) / 2;
                    y0 += (h - nh) / 2;
                    w = nw;
                    h = nh;
                }
                var p = new PropsMiniatura { dwFlags = 0x1 | 0x4 | 0x8 | 0x10, opacity = 255, fVisible = 1, fSourceClientAreaOnly = 0 };
                p.rcDestination = new Native.RECT { left = (int)Math.Round(x0), top = (int)Math.Round(y0), right = (int)Math.Round(x0 + w), bottom = (int)Math.Round(y0 + h) };
                DwmUpdateThumbnailProperties(c.Miniatura, ref p);
            }
        }

        void SoltarMiniaturas()
        {
            foreach (var c in cartoes)
                if (c.Miniatura != IntPtr.Zero) { DwmUnregisterThumbnail(c.Miniatura); c.Miniatura = IntPtr.Zero; }
        }

        void Ativar(Cartao c)
        {
            if (fechando) return;
            if (Native.IsIconic(c.H)) Native.ShowWindow(c.H, 9);   // SW_RESTORE
            Native.SetForegroundWindow(c.H);
            Fechar();
        }

        // O "x" do cartao: pede para aquela janela fechar (o app ainda pode perguntar se quer salvar)
        void FecharJanela(Cartao c)
        {
            Native.PostMessage(c.H, 0x0010, IntPtr.Zero, IntPtr.Zero);   // WM_CLOSE
            if (c.Miniatura != IntPtr.Zero) { DwmUnregisterThumbnail(c.Miniatura); c.Miniatura = IntPtr.Zero; }
            int i = cartoes.IndexOf(c);
            cartoes.Remove(c);
            grade.Children.Remove(c.Fundo);
            if (cartoes.Count == 0) { Fechar(); return; }
            if (selecionado >= cartoes.Count || selecionado > i) selecionado = Math.Max(0, Math.Min(selecionado - 1, cartoes.Count - 1));
            AtualizarContagem();
            MarcarSelecao();
            janela.UpdateLayout();
            Posicionar();
            janela.Dispatcher.BeginInvoke(new Action(AtualizarMiniaturas), DispatcherPriority.Loaded);
        }

        void AoTeclar(object s, KeyEventArgs e)
        {
            int n = cartoes.Count;
            if (n == 0) return;
            int colunas = Math.Min(4, n);
            switch (e.Key)
            {
                case Key.Escape: Fechar(); break;
                case Key.Enter: case Key.Space: Ativar(cartoes[selecionado]); break;
                case Key.Right: case Key.Tab: selecionado = (selecionado + 1) % n; break;
                case Key.Left: selecionado = (selecionado - 1 + n) % n; break;
                case Key.Down: if (selecionado + colunas < n) selecionado += colunas; break;
                case Key.Up: if (selecionado - colunas >= 0) selecionado -= colunas; break;
                default: return;
            }
            e.Handled = true;
            if (!fechando) MarcarSelecao();
        }

        void Fechar()
        {
            if (fechando) return;
            fechando = true;
            if (aberto == this) aberto = null;
            ultimaAncora = ancora;
            fechouEm = DateTime.Now;
            try { janela.Close(); } catch { }
        }
    }
}
