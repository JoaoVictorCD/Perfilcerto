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
    class BarraTopo
    {
        const double Altura = 28;
        readonly ShellMac shell;
        readonly Config cfg;
        readonly Tema tema;
        public Window Janela;
        public AppBar Barra;
        public IntPtr Monitor;
        public bool Sobreposta;
        readonly bool principal;
        readonly Native.RECT area;
        TextBlock txtApp, txtRelogio, txtBateria, txtBateriaIcone;
        Border itemBateria;
        StackPanel painelBandeja;
        string ultimoRelogio = "", assinaturaBandeja = null, ultimaDicaBateria = "Bateria";

        public BarraTopo(ShellMac shell, Config cfg, Tema tema, Tela tela)
        {
            area = tela.Area;
            Monitor = tela.H;
            principal = tela.Principal;
            this.shell = shell;
            this.cfg = cfg;
            this.tema = tema;
            Janela = JanelaUtil.Nova("MacShell Barra", tema.FundoBarra);

            var grade = new Grid();
            grade.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grade.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grade.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var esq = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 0, 0) };
            // Como o menu da maca do Mac: apps, ajustes e energia
            Border botaoIniciar = null;
            botaoIniciar = Item(LogoOuSimbolo(), () => shell.MenuSistema(botaoIniciar));
            botaoIniciar.MouseRightButtonUp += (s, e) => { e.Handled = true; shell.MenuSistema(botaoIniciar); };
            esq.Children.Add(botaoIniciar);
            txtApp = Texto("", true, Estilo.Fonte, 13);
            txtApp.MaxWidth = 320;
            txtApp.TextTrimming = TextTrimming.CharacterEllipsis;
            Border itemApp = null;
            itemApp = Item(txtApp, () => shell.MenuApp(itemApp));
            esq.Children.Add(itemApp);
            Grid.SetColumn(esq, 0);
            grade.Children.Add(esq);

            var dir = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 6, 0) };
            // A barra de tarefas do Windows pode ser mostrada pelo botao direito > "Mostrar barra de tarefas do Windows"
            painelBandeja = new StackPanel { Orientation = Orientation.Horizontal };
            dir.Children.Add(painelBandeja);
            txtBateria = Texto("", false, Estilo.Fonte, 13);
            txtBateriaIcone = Texto("", false, Estilo.FonteIcones, 15);
            txtBateriaIcone.Margin = new Thickness(0, 1, 6, 0);
            var bateriaConteudo = new StackPanel { Orientation = Orientation.Horizontal };
            bateriaConteudo.Children.Add(txtBateriaIcone);
            bateriaConteudo.Children.Add(txtBateria);
            itemBateria = Item(bateriaConteudo, () => Abrir.Url("ms-settings:batterysaver"));
            itemBateria.ToolTip = "Bateria";
            itemBateria.Visibility = Visibility.Collapsed;
            dir.Children.Add(itemBateria);
            var lupa = Item(Texto("\uE721", false, Estilo.FonteIcones, 13), shell.AbrirBusca);
            lupa.ToolTip = "Buscar (Alt+Espaço)";
            dir.Children.Add(lupa);
            var rapidas = Item(Texto("\uE713", false, Estilo.FonteIcones, 13), Teclas.ConfigRapidas);
            rapidas.ToolTip = "Wi-Fi, som e brilho";
            dir.Children.Add(rapidas);
            txtRelogio = Texto("", false, Estilo.Fonte, 13);
            var relogio = Item(txtRelogio, Teclas.Notificacoes);
            relogio.ToolTip = "Notificações e calendário";
            dir.Children.Add(relogio);
            Grid.SetColumn(dir, 2);
            grade.Children.Add(dir);

            grade.Background = Brushes.Transparent;
            grade.MouseRightButtonUp += (s, e) => { e.Handled = true; shell.MenuGeral(grade); };
            Janela.Content = grade;
        }

        // Logo personalizado: um arquivo logo.png (ou .ico/.jpg) na pasta do MacShell substitui o ⌘.
        // Por padrao vira um icone de uma cor so, como o logo da barra do Mac.
        UIElement LogoOuSimbolo()
        {
            foreach (var nome in new[] { "logo.png", "logo.ico", "logo.jpg" })
            {
                string arq = Path.Combine(Programa.Pasta, nome);
                if (!File.Exists(arq)) continue;
                try
                {
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.UriSource = new Uri(arq);
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.DecodePixelHeight = 64;
                    bi.EndInit();
                    bi.Freeze();
                    double alt = 17, larg = Math.Min(34, alt * bi.PixelWidth / Math.Max(1, bi.PixelHeight));
                    if (cfg.LogoMonocromatico)
                    {
                        var mascara = new ImageBrush(bi) { Stretch = Stretch.Uniform };
                        mascara.Freeze();
                        return new System.Windows.Shapes.Rectangle
                        {
                            Width = larg, Height = alt, Fill = tema.Texto, OpacityMask = mascara,
                            VerticalAlignment = VerticalAlignment.Center
                        };
                    }
                    var img = new Image { Source = bi, Width = larg, Height = alt, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    return img;
                }
                catch (Exception ex) { Programa.Log("Logo: " + ex.Message); }
            }
            return Texto("\u2318", true, Estilo.Fonte, 15);
        }

        TextBlock Texto(string t, bool negrito, FontFamily fonte, double tamanho)
        {
            var tb = new TextBlock
            {
                Text = t,
                Foreground = tema.Texto,
                FontFamily = fonte,
                FontSize = tamanho,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (negrito) tb.FontWeight = FontWeights.SemiBold;
            return tb;
        }

        Border Item(UIElement conteudo, Action clique)
        {
            var b = new Border
            {
                Child = conteudo,
                Padding = new Thickness(9, 0, 9, 0),
                Margin = new Thickness(1, 3, 1, 3),
                CornerRadius = new CornerRadius(5),
                Background = Brushes.Transparent
            };
            b.MouseEnter += (s, e) => b.Background = tema.Destaque;
            b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; clique(); };
            return b;
        }

        public void Mostrar(int alturaSobrepostaPx)
        {
            JanelaUtil.SemAtivacao(Janela);
            HwndSource.FromHwnd(JanelaUtil.Handle(Janela)).AddHook(WndProc);
            double fatorTela = Native.FatorDoMonitor(Monitor, JanelaUtil.Escala(Janela));
            var conteudoBarra = Janela.Content as FrameworkElement;
            if (conteudoBarra != null && Math.Abs(fatorTela - 1) > 0.01) conteudoBarra.LayoutTransform = new ScaleTransform(fatorTela, fatorTela);
            if (alturaSobrepostaPx > 0)
            {
                // Ocupa o espaco que o Windows ja reserva para a propria barra (no topo)
                double esc = JanelaUtil.Escala(Janela);
                Sobreposta = true;
                int alt = Math.Max(alturaSobrepostaPx, (int)(24 * esc));
                Native.SetWindowPos(JanelaUtil.Handle(Janela), IntPtr.Zero, area.left, area.top, area.right - area.left, alt, 0x0004 | 0x0010);
            }
            else
            {
                Barra = new AppBar(Janela, AppBar.TOPO, Math.Ceiling(Altura * fatorTela), 0, "Topo", area);
                Barra.Registrar();
            }
            Janela.Show();
        }

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (Barra != null && msg == (int)Barra.MsgCallback)
            {
                if (wParam.ToInt64() == 1) Barra.Posicionar(); // ABN_POSCHANGED
            }
            else if (!principal) { }   // os avisos abaixo chegam a todas as barras; uma basta
            else if (shell.MsgTaskbarCreated != 0 && msg == (int)shell.MsgTaskbarCreated)
            {
                shell.AoReiniciarExplorer();
            }
            else if (msg == 0x007E) // WM_DISPLAYCHANGE: monitor ligado, desligado ou trocado
            {
                shell.AoMudarTelas();
            }
            return IntPtr.Zero;
        }

        public void Visivel(bool v)
        {
            if (v) Janela.Show(); else Janela.Hide();
        }

        public void DefinirApp(string nome) { txtApp.Text = nome; }

        public void AtualizarBandeja(List<string> caminhos)
        {
            string assinatura = string.Join("|", caminhos);
            if (assinatura == assinaturaBandeja) return;
            assinaturaBandeja = assinatura;
            painelBandeja.Children.Clear();
            int max = cfg.MaxIconesBarra;
            var visiveis = caminhos.Take(max).ToList();
            var extras = caminhos.Skip(max).ToList();
            foreach (var c in visiveis) painelBandeja.Children.Add(CriarIconeBandeja(c));
            if (extras.Count > 0)
            {
                var txt = Texto("+" + extras.Count, false, Estilo.Fonte, 12);
                txt.Foreground = tema.TextoFraco;
                Border mais = null;
                mais = Item(txt, () => MenuExtras(extras, mais));
                mais.Padding = new Thickness(6, 0, 6, 0);
                mais.ToolTip = "Outros programas em segundo plano";
                painelBandeja.Children.Add(mais);
            }
        }

        UIElement IconeImagem(string caminho, string nome, double tamanho, out Image imagem)
        {
            imagem = null;
            var img = Icones.Obter(caminho, 32);
            if (img == null) return Icones.Letra(nome, tamanho);
            imagem = new Image
            {
                Source = cfg.IconesColoridos ? img : Icones.Cinza(img),
                Width = tamanho,
                Height = tamanho,
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(imagem, BitmapScalingMode.HighQuality);
            return imagem;
        }

        UIElement CriarIconeBandeja(string caminho)
        {
            string nome = Janelas.NomeDoExe(caminho);
            Image im;
            var icone = IconeImagem(caminho, nome, 16, out im);
            Border item = null;
            item = Item(icone, () => Abrir.Executar(caminho));
            item.Padding = new Thickness(6, 0, 6, 0);
            item.ToolTip = nome;
            if (im != null && !cfg.IconesColoridos)
            {
                // Mostra a cor original ao passar o mouse
                var cinza = im.Source;
                var cor = Icones.Obter(caminho, 32);
                item.MouseEnter += (s, e) => im.Source = cor;
                item.MouseLeave += (s, e) => im.Source = cinza;
            }
            item.MouseRightButtonUp += (s, e) =>
            {
                e.Handled = true;
                var cm = new ContextMenu();
                AdicionarAcoesBandeja(cm, nome, caminho);
                cm.Items.Add(new Separator());
                cm.Items.Add(ShellMac.Mi("Mostrar todos os ícones da bandeja do Windows", shell.AlternarBarraWindows));
                cm.PlacementTarget = item;
                cm.Placement = PlacementMode.Bottom;
                cm.IsOpen = true;
            };
            return item;
        }

        void AdicionarAcoesBandeja(ItemsControl menu, string nome, string caminho)
        {
            menu.Items.Add(ShellMac.Mi("Abrir " + nome, () => Abrir.Executar(caminho)));
            menu.Items.Add(ShellMac.Mi("Esconder da barra", () => { Janelas.Ocultar(nome); assinaturaBandeja = null; shell.AtualizarBandejaAgora(); }));
            // O PerfilCerto sai pelo proprio menu: encerrar o processo pularia a volta das configuracoes da placa
            if (caminho == null || caminho.IndexOf("perfilcerto", StringComparison.OrdinalIgnoreCase) < 0)
                menu.Items.Add(ShellMac.Mi("Encerrar " + nome, () => Encerrar(caminho)));
        }

        void MenuExtras(List<string> extras, UIElement alvo)
        {
            var cm = new ContextMenu();
            foreach (var c in extras)
            {
                string caminho = c;
                string nome = Janelas.NomeDoExe(caminho);
                Image im;
                var icone = IconeImagem(caminho, nome, 16, out im);
                var sub = new MenuItem { Header = nome, Icon = icone };
                AdicionarAcoesBandeja(sub, nome, caminho);
                cm.Items.Add(sub);
            }
            cm.Items.Add(new Separator());
            cm.Items.Add(ShellMac.Mi("Mostrar todos os ícones da bandeja do Windows", shell.AlternarBarraWindows));
            cm.PlacementTarget = alvo;
            cm.Placement = PlacementMode.Bottom;
            cm.IsOpen = true;
        }

        static void Encerrar(string caminho)
        {
            string nome = Path.GetFileNameWithoutExtension(caminho);
            foreach (var p in Process.GetProcessesByName(nome))
            {
                try
                {
                    string cam = Native.CaminhoProcesso((uint)p.Id);
                    if (cam != null && cam.Equals(caminho, StringComparison.OrdinalIgnoreCase)) p.Kill();
                }
                catch { }
                finally { p.Dispose(); }
            }
        }

        public void AtualizarRelogio()
        {
            string s = DateTime.Now.ToString("ddd d 'de' MMM  HH:mm", Estilo.PtBr).Replace(".", "");
            if (s.Length > 0) s = char.ToUpper(s[0]) + s.Substring(1);
            if (s != ultimoRelogio) { txtRelogio.Text = s; ultimoRelogio = s; }

            if (!cfg.MostrarBateria) return;
            Native.SYSTEM_POWER_STATUS ps;
            if (Native.GetSystemPowerStatus(out ps) && ps.BatteryFlag != 128 && ps.BatteryLifePercent <= 100)
            {
                itemBateria.Visibility = Visibility.Visible;
                int nivel = (int)Math.Round(ps.BatteryLifePercent / 10.0);
                bool carregando = ps.ACLineStatus == 1;
                // Segoe Fluent/MDL2: Battery0..10 = EBA0..EBAA, BatteryCharging0..10 = EBAB..EBB5
                txtBateriaIcone.Text = ((char)((carregando ? 0xEBAB : 0xEBA0) + nivel)).ToString();
                txtBateria.Text = ps.BatteryLifePercent + "%";
                var pc = CanalPerfilCerto.Atual;
                string dica = "Bateria";
                if (pc != null && pc.PerfilNome != null) dica += "\nPerfil: " + pc.PerfilNome;
                if (pc != null && pc.LimiteCarga.HasValue) dica += "\nLimite de carga: " + pc.LimiteCarga.Value.ToString("0") + "%";
                if (dica != ultimaDicaBateria) { itemBateria.ToolTip = dica; ultimaDicaBateria = dica; }
            }
            else itemBateria.Visibility = Visibility.Collapsed;
        }
    }
}
