using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace MacShell
{
    class MenuApps
    {
        class ItemApp
        {
            public AppIndexado App;
            public Border Visual;
            public Border CaixaIcone;
            public bool IconeCarregado;
        }


        const double TamIcone = 56, LarguraItem = 122, LarguraJanela = 720, AlturaJanela = 600;
        readonly ShellMac shell;
        readonly Tema tema;
        Window Janela;
        TextBox caixa;
        TextBlock dica, vazio;
        Border pilula;
        WrapPanel grade;
        ScrollViewer rolagem;
        FrameworkElement conteudo;
        readonly List<ItemApp> itens = new List<ItemApp>();
        List<ItemApp> visiveis = new List<ItemApp>();
        DateTime montadoEm = DateTime.MinValue;
        int sel = -1;
        bool carregandoIcones;
        Brush pincelSelecao;

        public MenuApps(ShellMac shell, Tema tema)
        {
            this.shell = shell;
            this.tema = tema;
        }

        // Prepara a janela, a lista e os icones alguns segundos depois de o MacShell abrir,
        // para o menu aparecer na hora quando voce chamar
        public void Preaquecer()
        {
            if (Janela == null) Criar();
            if (IndiceApps.Lista.Count == 0) IndiceApps.Atualizar(false, Remontar);
            Remontar();
        }

        void Criar()
        {
            bool escuro = ((SolidColorBrush)tema.Texto).Color.R > 128;
            var fundo = new SolidColorBrush(escuro ? Color.FromRgb(0x22, 0x22, 0x25) : Color.FromRgb(0xF6, 0xF6, 0xF8));
            fundo.Freeze();
            var sb = new SolidColorBrush(escuro ? Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x30, 0x00, 0x00, 0x00));
            sb.Freeze();
            pincelSelecao = sb;

            // Janela normal (sem transparencia): o Windows desenha direto na placa de video
            Janela = new Window
            {
                Title = "MacShell Apps",
                WindowStyle = WindowStyle.None,
                AllowsTransparency = false,
                Background = fundo,
                Topmost = true,
                ShowInTaskbar = false,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Width = LarguraJanela,
                Height = AlturaJanela,
                UseLayoutRounding = true
            };
            TextOptions.SetTextFormattingMode(Janela, TextFormattingMode.Display);

            var borda = new Border { BorderBrush = tema.Borda, BorderThickness = new Thickness(1) };
            var raiz = new DockPanel { Background = Brushes.Transparent };

            pilula = new Border
            {
                Height = 36,
                CornerRadius = new CornerRadius(18),
                Background = tema.Destaque,
                BorderBrush = tema.Borda,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(24, 22, 24, 14)
            };
            var areaBusca = new Grid();
            areaBusca.Children.Add(new TextBlock
            {
                Text = "\uE721",
                FontFamily = Estilo.FonteIcones,
                FontSize = 14,
                Foreground = tema.TextoFraco,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(14, 0, 0, 0),
                IsHitTestVisible = false
            });
            dica = new TextBlock
            {
                Text = "Buscar apps",
                FontFamily = Estilo.Fonte,
                FontSize = 14,
                Foreground = tema.TextoFraco,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(40, 0, 0, 0),
                IsHitTestVisible = false
            };
            caixa = new TextBox
            {
                FontFamily = Estilo.Fonte,
                FontSize = 14,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = tema.Texto,
                CaretBrush = tema.Texto,
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(36, 0, 14, 0)
            };
            areaBusca.Children.Add(dica);
            areaBusca.Children.Add(caixa);
            pilula.Child = areaBusca;
            DockPanel.SetDock(pilula, Dock.Top);
            raiz.Children.Add(pilula);

            var areaGrade = new Grid();
            // Grade centralizada e sem a barra de rolagem clara do Windows (a roda do mouse continua rolando)
            grade = new WrapPanel { Margin = new Thickness(18, 0, 18, 18), HorizontalAlignment = HorizontalAlignment.Center };
            rolagem = new ScrollViewer
            {
                Content = grade,
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false,
                Background = Brushes.Transparent
            };
            vazio = new TextBlock
            {
                Text = "Nenhum app encontrado",
                FontFamily = Estilo.Fonte,
                FontSize = 14,
                Foreground = tema.TextoFraco,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 60, 0, 0),
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };
            areaGrade.Children.Add(rolagem);
            areaGrade.Children.Add(vazio);
            raiz.Children.Add(areaGrade);
            borda.Child = raiz;
            conteudo = raiz;

            raiz.MouseRightButtonUp += (s, e) =>
            {
                if (!NoFundo(e.OriginalSource as DependencyObject)) return;
                e.Handled = true;
                int n = IndiceApps.QuantidadeOcultos();
                if (n == 0) return;
                var cm = new ContextMenu();
                cm.Items.Add(ShellMac.Mi("Mostrar apps ocultos (" + n + ")", () =>
                {
                    IndiceApps.MostrarOcultos();
                    IndiceApps.Atualizar(true, Remontar);
                }));
                cm.PlacementTarget = raiz;
                cm.Placement = PlacementMode.MousePoint;
                cm.IsOpen = true;
            };

            caixa.TextChanged += (s, e) => Filtrar();
            Janela.PreviewKeyDown += AoTeclar;
            Janela.Deactivated += (s, e) => Esconder();
            Janela.Content = borda;

            JanelaUtil.BordaDoWindows11(JanelaUtil.Handle(Janela), escuro);
        }

        bool NoFundo(DependencyObject d)
        {
            while (d != null)
            {
                if (d == pilula || d is ScrollBar) return false;
                var b = d as Border;
                if (b != null && b.Tag is ItemApp) return false;
                d = VisualTreeHelper.GetParent(d);
            }
            return true;
        }

        void AoTeclar(object s, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (caixa.Text.Length > 0) caixa.Text = "";
                else Esconder();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                if (sel >= 0 && sel < visiveis.Count) Abrir(visiveis[sel].App);
                else if (visiveis.Count > 0) Abrir(visiveis[0].App);
                e.Handled = true;
            }
            else if (e.Key == Key.Left || e.Key == Key.Right || e.Key == Key.Up || e.Key == Key.Down)
            {
                if (visiveis.Count == 0) return;
                int colunas = Math.Max(1, (int)(grade.ActualWidth / LarguraItem));
                int passo = e.Key == Key.Left ? -1 : e.Key == Key.Right ? 1 : e.Key == Key.Up ? -colunas : colunas;
                int novo = sel < 0 ? 0 : sel + passo;
                Selecionar(Math.Max(0, Math.Min(visiveis.Count - 1, novo)));
                e.Handled = true;
            }
        }

        void Selecionar(int i)
        {
            if (sel >= 0 && sel < visiveis.Count) visiveis[sel].Visual.Background = Brushes.Transparent;
            sel = i;
            if (sel >= 0 && sel < visiveis.Count)
            {
                visiveis[sel].Visual.Background = pincelSelecao;
                visiveis[sel].Visual.BringIntoView();
            }
        }

        bool Selecionado(ItemApp it)
        {
            return sel >= 0 && sel < visiveis.Count && visiveis[sel] == it;
        }

        // So reconstroi a grade quando a lista de apps mudou de verdade
        void Montar()
        {
            if (montadoEm == IndiceApps.Em && itens.Count > 0) return;
            montadoEm = IndiceApps.Em;
            grade.Children.Clear();
            itens.Clear();
            foreach (var app in IndiceApps.Lista)
            {
                var item = new ItemApp { App = app };
                ImageSource img;
                if (Icones.JaBuscado(app.Caminho, 64, out img) && img != null)
                {
                    item.CaixaIcone = new Border { Width = TamIcone, Height = TamIcone, Child = ImagemIcone(img) };
                    item.IconeCarregado = true;
                }
                else item.CaixaIcone = new Border { Width = TamIcone, Height = TamIcone, Child = Icones.Letra(app.Nome, TamIcone) };

                var nome = new TextBlock
                {
                    Text = app.Nome,
                    FontFamily = Estilo.Fonte,
                    FontSize = 12,
                    Foreground = tema.Texto,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxHeight = 32,
                    Margin = new Thickness(0, 6, 0, 0)
                };
                var pilha = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                pilha.Children.Add(item.CaixaIcone);
                pilha.Children.Add(nome);
                var visual = new Border
                {
                    Tag = item,
                    Width = LarguraItem - 8,
                    Height = 112,
                    Margin = new Thickness(4),
                    Padding = new Thickness(6, 10, 6, 6),
                    CornerRadius = new CornerRadius(12),
                    Background = Brushes.Transparent,
                    Child = pilha
                };
                var it = item;
                visual.MouseEnter += (s, e) => { if (!Selecionado(it)) visual.Background = tema.Destaque; };
                visual.MouseLeave += (s, e) => { if (!Selecionado(it)) visual.Background = Brushes.Transparent; };
                visual.MouseLeftButtonUp += (s, e) => { e.Handled = true; Abrir(app); };
                visual.MouseRightButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    var cm = new ContextMenu();
                    cm.Items.Add(ShellMac.Mi("Abrir", () => Abrir(app)));
                    cm.Items.Add(ShellMac.Mi("Manter no Dock", () => { DockArquivo.Adicionar(app.Nome, app.Caminho); shell.RecarregarDock(); }));
                    cm.Items.Add(new Separator());
                    cm.Items.Add(ShellMac.Mi("Ocultar do menu", () =>
                    {
                        IndiceApps.Ocultar(app.Nome);
                        itens.Remove(it);
                        grade.Children.Remove(visual);
                        visiveis.Remove(it);
                        sel = -1;
                    }));
                    cm.PlacementTarget = visual;
                    cm.Placement = PlacementMode.MousePoint;
                    cm.IsOpen = true;
                };
                item.Visual = visual;
                itens.Add(item);
                grade.Children.Add(visual);
            }
        }

        // Grade nova quando a lista de apps muda, e os icones carregam aos poucos
        void Remontar()
        {
            if (Janela == null) return;
            Montar();
            Filtrar();
            Janela.Dispatcher.BeginInvoke(new Action(CarregarIcones), DispatcherPriority.ApplicationIdle);
        }

        Image ImagemIcone(ImageSource img)
        {
            var im = new Image { Source = img, Width = TamIcone, Height = TamIcone };
            RenderOptions.SetBitmapScalingMode(im, BitmapScalingMode.HighQuality);
            return im;
        }

        void PorIcone(ItemApp it, ImageSource img)
        {
            it.IconeCarregado = true;                     // sem icone, fica a letra: nao tenta de novo
            if (img != null) it.CaixaIcone.Child = ImagemIcone(img);
        }

        // Os icones chegam aos poucos de outra thread, com o menu aberto ou nao
        void CarregarIcones()
        {
            if (carregandoIcones) return;
            var faltam = new List<ItemApp>();
            foreach (var it in itens.Where(x => !x.IconeCarregado))
            {
                ImageSource img;
                if (Icones.JaBuscado(it.App.Caminho, 64, out img)) PorIcone(it, img); else faltam.Add(it);
            }
            if (faltam.Count == 0) return;
            carregandoIcones = true;
            Icones.ObterEmSegundoPlano(faltam.Select(x => x.App.Caminho).ToList(), 64,
                (i, img) => PorIcone(faltam[i], img),
                () =>
                {
                    carregandoIcones = false;
                    CarregarIcones();                     // a lista pode ter mudado no meio
                });
        }

        void Filtrar()
        {
            string q = IndiceApps.SemAcento(caixa.Text.Trim());
            dica.Visibility = caixa.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (sel >= 0 && sel < visiveis.Count) visiveis[sel].Visual.Background = Brushes.Transparent;
            sel = -1;
            visiveis = new List<ItemApp>();
            foreach (var it in itens)
            {
                bool ok = q.Length == 0 || it.App.NomeBusca.Contains(q);
                it.Visual.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
                if (ok) visiveis.Add(it);
            }
            vazio.Visibility = visiveis.Count == 0 && q.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            rolagem.ScrollToTop();
            if (q.Length > 0 && visiveis.Count > 0) Selecionar(0);
        }

        void Abrir(AppIndexado app)
        {
            Esconder();
            MacShell.Abrir.Executar(app.Caminho);
        }

        public void Alternar(IntPtr monitor)
        {
            if (Janela != null && Janela.IsVisible) Esconder(); else Mostrar(monitor);
        }

        void Mostrar(IntPtr monitor)
        {
            if (Janela == null) Preaquecer();
            caixa.Text = "";
            Filtrar();

            // Centraliza no monitor onde voce clicou, no tamanho certo para a escala dele
            double esc = JanelaUtil.Escala(Janela);
            double fator = Native.FatorDoMonitor(monitor, esc);
            Janela.Width = LarguraJanela * fator;
            Janela.Height = AlturaJanela * fator;
            conteudo.LayoutTransform = Math.Abs(fator - 1) > 0.01 ? new ScaleTransform(fator, fator) : null;
            var mi = new Native.MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO));
            if (monitor != IntPtr.Zero && Native.GetMonitorInfo(monitor, ref mi))
            {
                var w = mi.rcWork;
                Janela.Left = (w.left + (w.right - w.left - LarguraJanela * fator * esc) / 2) / esc;
                Janela.Top = (w.top + (w.bottom - w.top - AlturaJanela * fator * esc) / 2) / esc;
            }
            else
            {
                var area = SystemParameters.WorkArea;
                Janela.Left = area.Left + (area.Width - LarguraJanela) / 2;
                Janela.Top = area.Top + (area.Height - AlturaJanela) / 2;
            }
            conteudo.Opacity = 0;
            Janela.Show();
            Janela.Activate();
            Native.SetForegroundWindow(new WindowInteropHelper(Janela).Handle);
            caixa.Focus();
            Keyboard.Focus(caixa);
            conteudo.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(110)));

            // Confere se instalou ou removeu apps, sem atrasar a abertura
            IndiceApps.AtualizarSeVelho(10, Remontar);
            Janela.Dispatcher.BeginInvoke(new Action(CarregarIcones), DispatcherPriority.ApplicationIdle);
        }

        void Esconder()
        {
            if (Janela != null && Janela.IsVisible) Janela.Hide();
        }
    }
}
