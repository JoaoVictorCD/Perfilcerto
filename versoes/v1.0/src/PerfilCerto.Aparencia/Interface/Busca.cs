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
    class Busca
    {
        class Resultado
        {
            public string Titulo, Sub, Caminho, Glifo;
            public bool GlifoEhTexto, PodeFixar;
            public Action Acao;
        }

        const int ID_ATALHO = 0x4D41;
        const double LarguraJanela = 720;
        readonly ShellMac shell;
        FrameworkElement conteudoBusca;
        readonly Tema tema;
        Window Janela;
        TextBox caixa;
        TextBlock dica;
        StackPanel painel;
        IntPtr hwnd;
        bool atalhoRegistrado;
        List<Resultado> resultados = new List<Resultado>();
        readonly List<Border> linhas = new List<Border>();
        int sel;

        public Busca(ShellMac shell, Tema tema)
        {
            this.shell = shell;
            this.tema = tema;
        }

        public void Preparar()
        {
            Janela = JanelaUtil.Nova("MacShell Busca", Brushes.Transparent);
            Janela.Width = LarguraJanela;
            Janela.SizeToContent = SizeToContent.Height;

            var fundo = new Border
            {
                CornerRadius = new CornerRadius(14),
                Background = tema.FundoBusca,
                BorderBrush = tema.Borda,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(20),
                Effect = new DropShadowEffect { BlurRadius = 30, ShadowDepth = 6, Opacity = 0.35, Color = Colors.Black }
            };
            var pilha = new StackPanel();

            var linhaBusca = new DockPanel();
            var lupa = new TextBlock
            {
                Text = "\uE721",
                FontFamily = Estilo.FonteIcones,
                FontSize = 20,
                Foreground = tema.TextoFraco,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 12, 0)
            };
            DockPanel.SetDock(lupa, Dock.Left);
            linhaBusca.Children.Add(lupa);

            var areaTexto = new Grid();
            dica = new TextBlock
            {
                Text = "Buscar apps, fazer contas ou pesquisar na web",
                FontFamily = Estilo.Fonte,
                FontSize = 22,
                Foreground = tema.TextoFraco,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                Margin = new Thickness(3, 0, 0, 0)
            };
            caixa = new TextBox
            {
                FontFamily = Estilo.Fonte,
                FontSize = 22,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = tema.Texto,
                CaretBrush = tema.Texto,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            areaTexto.Children.Add(dica);
            areaTexto.Children.Add(caixa);
            linhaBusca.Children.Add(areaTexto);
            pilha.Children.Add(linhaBusca);

            painel = new StackPanel { Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
            pilha.Children.Add(painel);
            fundo.Child = pilha;
            Janela.Content = fundo;
            conteudoBusca = fundo;

            caixa.TextChanged += (s, e) => Atualizar();
            caixa.PreviewKeyDown += AoTeclar;
            Janela.Deactivated += (s, e) => Esconder();

            hwnd = JanelaUtil.Handle(Janela);
            HwndSource.FromHwnd(hwnd).AddHook(WndProc);
            // Alt+Espaco (como Cmd+Espaco no Mac). Se outro programa ja usa, tenta Ctrl+Alt+Espaco.
            atalhoRegistrado = Native.RegisterHotKey(hwnd, ID_ATALHO, 0x1 | 0x4000, 0x20);
            if (!atalhoRegistrado)
            {
                atalhoRegistrado = Native.RegisterHotKey(hwnd, ID_ATALHO, 0x1 | 0x2 | 0x4000, 0x20);
                Programa.Log("Alt+Espaco ja estava em uso; usando Ctrl+Alt+Espaco");
            }

            // Monta a lista de apps alguns segundos depois de iniciar, sem atrasar a abertura
            var t = new DispatcherTimer(DispatcherPriority.ApplicationIdle);
            t.Interval = TimeSpan.FromSeconds(4);
            t.Tick += (s, e) => { t.Stop(); IndiceApps.Atualizar(); };   // em segundo plano
            t.Start();
        }

        public void Desregistrar()
        {
            if (atalhoRegistrado) Native.UnregisterHotKey(hwnd, ID_ATALHO);
            atalhoRegistrado = false;
        }

        IntPtr WndProc(IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == 0x0312 && wParam.ToInt64() == ID_ATALHO)
            {
                handled = true;
                Alternar();
            }
            return IntPtr.Zero;
        }

        public void Alternar()
        {
            if (Janela.IsVisible) Esconder(); else Mostrar();
        }

        void Mostrar()
        {
            IndiceApps.AtualizarSeVelho(10, () => { if (Janela.IsVisible) Atualizar(); });
            caixa.Text = "";
            Atualizar();
            // No monitor onde esta o mouse, como o menu de apps
            IntPtr monitor = Native.MonitorDoMouse();
            double esc = JanelaUtil.Escala(Janela);
            double fator = Native.FatorDoMonitor(monitor, esc);
            Janela.Width = LarguraJanela * fator;
            conteudoBusca.LayoutTransform = Math.Abs(fator - 1) > 0.01 ? new ScaleTransform(fator, fator) : null;
            var mi = new Native.MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO));
            if (monitor != IntPtr.Zero && Native.GetMonitorInfo(monitor, ref mi))
            {
                var w = mi.rcWork;
                Janela.Left = (w.left + (w.right - w.left - LarguraJanela * fator * esc) / 2) / esc;
                Janela.Top = (w.top + (w.bottom - w.top) * 0.18) / esc;
            }
            else
            {
                Janela.Left = (SystemParameters.PrimaryScreenWidth - Janela.Width) / 2;
                Janela.Top = SystemParameters.PrimaryScreenHeight * 0.18;
            }
            Janela.Show();
            Janela.Activate();
            Native.SetForegroundWindow(hwnd);
            caixa.Focus();
            Keyboard.Focus(caixa);
        }

        void Esconder()
        {
            if (Janela.IsVisible) Janela.Hide();
        }

        static int Pontuar(string nome, string q)
        {
            if (nome.StartsWith(q)) return 0;
            if (nome.Contains(" " + q)) return 1;
            if (nome.Contains(q)) return 2;
            string iniciais = string.Concat(nome.Split(' ').Where(w => w.Length > 0).Select(w => w[0]));
            if (q.Length >= 2 && iniciais.StartsWith(q)) return 3;
            return -1;
        }

        static string Calcular(string q)
        {
            if (!Regex.IsMatch(q, @"^[\d\s\.,\+\-\*/\(\)%]+$")) return null;
            if (!Regex.IsMatch(q, @"\d\s*[\+\-\*/%]\s*[\d\(]")) return null;
            try
            {
                object r = new System.Data.DataTable().Compute(q.Replace(",", "."), "");
                double d = Convert.ToDouble(r, CultureInfo.InvariantCulture);
                if (double.IsNaN(d) || double.IsInfinity(d)) return null;
                return d.ToString("0.##########", Estilo.PtBr);
            }
            catch { return null; }
        }

        void Atualizar()
        {
            string q = caixa.Text.Trim();
            dica.Visibility = caixa.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var res = new List<Resultado>();
            if (q.Length > 0)
            {
                string conta = Calcular(q);
                if (conta != null)
                {
                    res.Add(new Resultado
                    {
                        Titulo = "= " + conta,
                        Sub = "Enter copia o resultado",
                        Glifo = "=",
                        GlifoEhTexto = true,
                        Acao = () => Clipboard.SetText(conta)
                    });
                }
                string qb = IndiceApps.SemAcento(q);
                var achados = IndiceApps.Lista
                    .Select(a => new { A = a, P = Pontuar(a.NomeBusca, qb) })
                    .Where(x => x.P >= 0)
                    .OrderBy(x => x.P).ThenBy(x => x.A.Nome.Length)
                    .Take(7);
                foreach (var x in achados)
                {
                    var app = x.A;
                    res.Add(new Resultado
                    {
                        Titulo = app.Nome,
                        Sub = "Aplicativo",
                        Caminho = app.Caminho,
                        PodeFixar = true,
                        Acao = () => Abrir.Executar(app.Caminho)
                    });
                }
                res.Add(new Resultado
                {
                    Titulo = "Pesquisar \u201C" + q + "\u201D na web",
                    Sub = "Abre no navegador padrão",
                    Glifo = "\uE721",
                    Acao = () => Abrir.Url("https://www.google.com/search?q=" + Uri.EscapeDataString(q))
                });
            }
            resultados = res;
            sel = 0;
            Renderizar();
        }

        void Renderizar()
        {
            painel.Children.Clear();
            linhas.Clear();
            painel.Visibility = resultados.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            for (int i = 0; i < resultados.Count; i++)
            {
                var r = resultados[i];
                int idx = i;
                var linha = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(8, 6, 8, 6),
                    Background = Brushes.Transparent
                };
                var dp = new DockPanel();
                UIElement ic;
                if (r.Caminho != null)
                {
                    var img = Icones.Obter(r.Caminho, 64);
                    if (img != null)
                    {
                        var im = new Image { Source = img, Width = 32, Height = 32 };
                        RenderOptions.SetBitmapScalingMode(im, BitmapScalingMode.HighQuality);
                        ic = im;
                    }
                    else ic = Icones.Letra(r.Titulo, 32);
                }
                else
                {
                    ic = new TextBlock
                    {
                        Text = r.Glifo,
                        FontFamily = r.GlifoEhTexto ? Estilo.Fonte : Estilo.FonteIcones,
                        FontSize = r.GlifoEhTexto ? 24 : 18,
                        Width = 32,
                        TextAlignment = TextAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Foreground = tema.TextoFraco
                    };
                }
                var caixaIcone = new Border { Child = ic, Width = 32, Height = 32, Margin = new Thickness(0, 0, 12, 0) };
                DockPanel.SetDock(caixaIcone, Dock.Left);
                dp.Children.Add(caixaIcone);
                var textos = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                textos.Children.Add(new TextBlock
                {
                    Text = r.Titulo,
                    FontFamily = Estilo.Fonte,
                    FontSize = 15,
                    Foreground = tema.Texto,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                textos.Children.Add(new TextBlock
                {
                    Text = r.Sub,
                    FontFamily = Estilo.Fonte,
                    FontSize = 11,
                    Foreground = tema.TextoFraco
                });
                dp.Children.Add(textos);
                linha.Child = dp;

                linha.MouseEnter += (s, e) => Selecionar(idx);
                linha.MouseLeftButtonUp += (s, e) => { e.Handled = true; Executar(idx); };
                if (r.PodeFixar)
                {
                    linha.MouseRightButtonUp += (s, e) =>
                    {
                        e.Handled = true;
                        var cm = new ContextMenu();
                        cm.Items.Add(ShellMac.Mi("Adicionar ao Dock", () => { DockArquivo.Adicionar(r.Titulo, r.Caminho); shell.RecarregarDock(); }));
                        cm.Items.Add(ShellMac.Mi("Abrir", () => Executar(idx)));
                        cm.PlacementTarget = linha;
                        cm.Placement = PlacementMode.MousePoint;
                        cm.IsOpen = true;
                    };
                }
                linhas.Add(linha);
                painel.Children.Add(linha);
            }
            Selecionar(sel);
        }

        void Selecionar(int i)
        {
            if (linhas.Count == 0) return;
            sel = Math.Max(0, Math.Min(linhas.Count - 1, i));
            for (int k = 0; k < linhas.Count; k++)
            {
                bool s = k == sel;
                linhas[k].Background = s ? tema.Selecao : Brushes.Transparent;
                var dp = (DockPanel)linhas[k].Child;
                var textos = (StackPanel)dp.Children[1];
                ((TextBlock)textos.Children[0]).Foreground = s ? Brushes.White : tema.Texto;
                ((TextBlock)textos.Children[1]).Foreground = s ? Brushes.White : tema.TextoFraco;
            }
        }

        void Executar(int i)
        {
            if (i < 0 || i >= resultados.Count) return;
            var r = resultados[i];
            Esconder();
            try { r.Acao(); } catch (Exception ex) { Programa.Log("Busca: " + ex.Message); }
        }

        void AoTeclar(object s, KeyEventArgs e)
        {
            if (e.Key == Key.Down) { Selecionar(sel + 1); e.Handled = true; }
            else if (e.Key == Key.Up) { Selecionar(sel - 1); e.Handled = true; }
            else if (e.Key == Key.Enter) { Executar(sel); e.Handled = true; }
            else if (e.Key == Key.Escape) { Esconder(); e.Handled = true; }
        }
    }
}
