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
    partial class DockJanela
    {
        // Um icone do dock: fixado (Caminho do dock.txt) ou aberto (Chave da janela)
        class ItemVisual
        {
            public Border Ponto;
            public string Caminho;
            public string Chave;
            public bool Fixado;
            public TranslateTransform Salto;
            public ScaleTransform Escala;
        }

        readonly ShellMac shell;
        readonly Config cfg;
        readonly Tema tema;
        public Window Janela;
        public AppBar Barra;
        public IntPtr Monitor;
        readonly Native.RECT area;
        readonly StackPanel painel;
        readonly StackPanel painelAbertos = new StackPanel { Orientation = Orientation.Horizontal };
        readonly List<ItemVisual> itens = new List<ItemVisual>();      // fixados
        readonly List<ItemVisual> abertos = new List<ItemVisual>();    // abertos nao fixados
        readonly List<string> ordemAbertos = new List<string>();
        readonly HashSet<string> atencao = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<ItemDock> fixados = new List<ItemDock>();
        string assinaturaAbertos = null;
        readonly double tam, folga, alturaReservada;
        readonly uint meuPid = (uint)Process.GetCurrentProcess().Id;
        uint msgShellHook;
        DispatcherTimer atualizarEmBreve;
        readonly ScaleTransform encolher = new ScaleTransform(1, 1);
        bool compacto;
        double fatorTela = 1.0;
        readonly TranslateTransform deslize = new TranslateTransform(0, 0);
        bool escondido;      // janela maximizada: dock fora da tela e sem reservar espaco
        bool espiando;       // escondido, mas mostrado porque o mouse encostou embaixo
        DispatcherTimer vigiaMouse;
        DateTime saiuEm = DateTime.MinValue;
        bool monitorAbaixo;  // outro monitor encostado embaixo: o mouse passa direto para ele
        static readonly SolidColorBrush Laranja = Pinta(Color.FromRgb(0xFF, 0x9F, 0x0A));

        static SolidColorBrush Pinta(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        public DockJanela(ShellMac shell, Config cfg, Tema tema, Tela tela)
        {
            area = tela.Area;
            Monitor = tela.H;
            this.shell = shell;
            this.cfg = cfg;
            this.tema = tema;
            tam = cfg.TamanhoIcone;
            folga = Math.Ceiling(tam * 0.45) + 6;   // espaco acima para o icone crescer e pular
            alturaReservada = tam + 22;

            Janela = JanelaUtil.Nova("MacShell Dock", Brushes.Transparent);
            var raiz = new Grid();
            painel = new StackPanel { Orientation = Orientation.Horizontal };
            var fundo = new Border
            {
                CornerRadius = new CornerRadius(Math.Round(tam * 0.36)),
                Background = tema.FundoDock,
                BorderBrush = tema.Borda,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(4, 4, 4, 1),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 4),
                Child = painel
            };
            fundo.MouseRightButtonUp += (s, e) => { e.Handled = true; shell.MenuGeral(fundo); };
            fundo.LayoutTransform = encolher;
            fundo.RenderTransform = deslize;
            raiz.Children.Add(fundo);
            Janela.Content = raiz;

            atualizarEmBreve = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            atualizarEmBreve.Tick += (s, e) => { atualizarEmBreve.Stop(); AtualizarIndicadores(); };
            Construir();
        }

        Border Separador()
        {
            return new Border { Width = 1, Margin = new Thickness(5, 8, 5, 10), Background = tema.Divisor };
        }

        // Apps fixados, depois os abertos (antes do ultimo separador, onde fica a Lixeira)
        public void Construir()
        {
            painel.Children.Clear();
            itens.Clear();
            fixados = DockArquivo.Carregar();
            painel.Children.Add(CriarBotaoApps());
            int ultimoSep = fixados.FindLastIndex(x => x.Separador);
            for (int k = 0; k < fixados.Count; k++)
            {
                if (k == ultimoSep) painel.Children.Add(painelAbertos);
                var it = fixados[k];
                if (it.Separador) { painel.Children.Add(Separador()); continue; }
                painel.Children.Add(CriarFixado(it));
            }
            if (ultimoSep < 0) painel.Children.Add(painelAbertos);
            assinaturaAbertos = null;
        }

        Grid CriarBotao(string dica, string nome, string caminhoIcone, out ItemVisual visual, UIElement iconeProprio = null)
        {
            var grade = new Grid { Width = tam + 4, Height = tam + 7, Background = Brushes.Transparent };
            var img = caminhoIcone != null && iconeProprio == null ? Icones.Obter(caminhoIcone, 128) : null;
            UIElement icone;
            if (iconeProprio != null) icone = iconeProprio;
            else if (img != null)
            {
                var i = new Image { Source = img, Width = tam, Height = tam };
                RenderOptions.SetBitmapScalingMode(i, BitmapScalingMode.HighQuality);
                icone = i;
            }
            else icone = Icones.Letra(nome, tam);

            var escala = new ScaleTransform(1, 1);
            var salto = new TranslateTransform(0, 0);
            var transf = new TransformGroup();
            transf.Children.Add(escala);
            transf.Children.Add(salto);
            var caixa = new Border
            {
                Child = icone,
                Width = tam,
                Height = tam,
                VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 1),
                RenderTransform = transf
            };
            var ponto = new Border
            {
                Width = 4,
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = tema.Ponto,
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 1),
                Visibility = Visibility.Hidden
            };
            grade.Children.Add(caixa);
            grade.Children.Add(ponto);

            grade.ToolTip = dica;
            ToolTipService.SetPlacement(grade, PlacementMode.Top);
            ToolTipService.SetInitialShowDelay(grade, 150);

            if (cfg.Animacoes)
            {
                grade.MouseEnter += (s, e) => Animar(escala, 1.3);
                grade.MouseLeave += (s, e) => Animar(escala, 1.0);
            }
            visual = new ItemVisual { Ponto = ponto, Salto = salto, Escala = escala };
            return grade;
        }

        // Icone do menu de apps: grade de quadradinhos coloridos, como o Launchpad
        UIElement CriarBotaoApps()
        {
            var fundo = new LinearGradientBrush(Color.FromRgb(0x5A, 0x5A, 0x62), Color.FromRgb(0x2C, 0x2C, 0x32), 90);
            fundo.Freeze();
            var quadros = new System.Windows.Controls.Primitives.UniformGrid { Rows = 3, Columns = 3, Margin = new Thickness(tam * 0.2) };
            Color[] cores =
            {
                Color.FromRgb(0xFF, 0x45, 0x3A), Color.FromRgb(0xFF, 0x9F, 0x0A), Color.FromRgb(0xFF, 0xD6, 0x0A),
                Color.FromRgb(0x30, 0xD1, 0x58), Color.FromRgb(0x64, 0xD2, 0xFF), Color.FromRgb(0x0A, 0x84, 0xFF),
                Color.FromRgb(0x5E, 0x5C, 0xE6), Color.FromRgb(0xBF, 0x5A, 0xF2), Color.FromRgb(0xFF, 0x37, 0x5F)
            };
            foreach (var c in cores)
                quadros.Children.Add(new Border { Background = Pinta(c), CornerRadius = new CornerRadius(tam * 0.05), Margin = new Thickness(tam * 0.035) });
            var icone = new Border { Width = tam, Height = tam, CornerRadius = new CornerRadius(tam * 0.23), Background = fundo, Child = quadros };
            ItemVisual v;
            var botao = CriarBotao("Aplicativos", "Aplicativos", null, out v, icone);
            botao.MouseLeftButtonUp += (s, e) => { e.Handled = true; shell.AbrirApps(); };
            return botao;
        }

        bool EhLixeira(string caminho)
        {
            return caminho != null && caminho.Equals("shell:RecycleBinFolder", StringComparison.OrdinalIgnoreCase);
        }

        UIElement CriarFixado(ItemDock it)
        {
            ItemVisual v;
            var grade = CriarBotao(it.Nome, it.Nome, it.Caminho, out v);
            v.Caminho = it.Caminho;
            v.Fixado = true;
            grade.MouseLeftButtonUp += (s, e) => { e.Handled = true; AtivarOuAbrir(it, v, grade); };
            grade.MouseRightButtonUp += (s, e) => { e.Handled = true; MenuDoFixado(it, grade); };
            // Botao do meio: abre outra janela do app
            grade.MouseDown += (s, e) =>
            {
                if (e.ChangedButton != MouseButton.Middle) return;
                e.Handled = true;
                if (!EhLixeira(it.Caminho)) { Abrir.Executar(it.Caminho); Pular(v, 2); }
            };
            ReceberArquivos(grade, v, it.Caminho);
            itens.Add(v);
            return grade;
        }

        // Arrastar arquivos para o icone abre com aquele app; para a Lixeira, manda para a Lixeira
        void ReceberArquivos(Grid grade, ItemVisual v, string caminho)
        {
            bool lixeira = EhLixeira(caminho);
            bool exe = caminho != null && caminho.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(caminho);
            if (!lixeira && !exe) return;
            grade.AllowDrop = true;
            grade.DragEnter += (s, e) =>
            {
                if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                Animar(v.Escala, 1.3);
            };
            grade.DragOver += (s, e) =>
            {
                e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
                    ? (lixeira ? DragDropEffects.Move : DragDropEffects.Copy)
                    : DragDropEffects.None;
                e.Handled = true;
            };
            grade.DragLeave += (s, e) => Animar(v.Escala, 1.0);
            grade.Drop += (s, e) =>
            {
                Animar(v.Escala, 1.0);
                var arquivos = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (arquivos == null || arquivos.Length == 0) return;
                e.Handled = true;
                if (lixeira) Lixeira.Enviar(arquivos);
                else
                {
                    try
                    {
                        string args = string.Join(" ", arquivos.Select(a => "\"" + a + "\""));
                        Process.Start(new ProcessStartInfo(caminho, args) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(caminho) });
                        Pular(v, 2);
                    }
                    catch (Exception ex) { Programa.Log("Abrir com: " + ex.Message); }
                }
            };
        }

        static void Animar(ScaleTransform t, double alvo)
        {
            var a = new DoubleAnimation(alvo, TimeSpan.FromMilliseconds(130));
            a.EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            t.BeginAnimation(ScaleTransform.ScaleXProperty, a);
            t.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        }

        // O icone "pula", como no Mac (ao abrir um app ou quando ele pede atencao)
        void Pular(ItemVisual v, int vezes)
        {
            if (v == null || v.Salto == null) return;
            var a = new DoubleAnimation(0, -tam * 0.4, TimeSpan.FromMilliseconds(230))
            {
                AutoReverse = true,
                RepeatBehavior = new RepeatBehavior(vezes),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            v.Salto.BeginAnimation(TranslateTransform.YProperty, a);
        }

        ItemVisual ItemDoPrograma(string exe)
        {
            if (exe == null) return null;
            var f = itens.FirstOrDefault(i => Janelas.Corresponde(i.Caminho, exe));
            if (f != null) return f;
            return abertos.FirstOrDefault(i => i.Caminho != null && i.Caminho.Equals(exe, StringComparison.OrdinalIgnoreCase));
        }

        public void AtualizarIndicadores(List<JanelaAberta> janelas = null)
        {
            if (janelas == null) janelas = Janelas.Listar(meuPid);

            // Quem pediu atencao deixa de pedir quando a janela vai para a frente
            string frente = Janelas.CaminhoDaJanela(Native.GetForegroundWindow());
            if (frente != null) atencao.Remove(frente);

            // Programas abertos que nao estao fixados, agrupados por programa
            var grupos = new Dictionary<string, List<JanelaAberta>>();
            foreach (var j in janelas)
            {
                var jj = j;
                if (fixados.Any(f => !f.Separador && Janelas.Corresponde(f.Caminho, jj.Caminho))) continue;
                List<JanelaAberta> g;
                if (!grupos.TryGetValue(j.Chave, out g)) { g = new List<JanelaAberta>(); grupos[j.Chave] = g; }
                g.Add(j);
            }
            ordemAbertos.RemoveAll(k => !grupos.ContainsKey(k));
            foreach (var k in grupos.Keys) if (!ordemAbertos.Contains(k)) ordemAbertos.Add(k);

            string assinatura = string.Join("|", ordemAbertos.Select(k => k + ":" + grupos[k].Count));
            if (assinatura != assinaturaAbertos)
            {
                assinaturaAbertos = assinatura;
                painelAbertos.Children.Clear();
                abertos.Clear();
                if (ordemAbertos.Count > 0) painelAbertos.Children.Add(Separador());
                foreach (var chave in ordemAbertos)
                {
                    var g = grupos[chave];
                    string caminho = g[0].Caminho;
                    string nome = caminho != null ? Janelas.NomeDoExe(caminho) : (g[0].Nome ?? "App");
                    string dica = g.Count > 1 ? nome + " (" + g.Count + " janelas)" : nome;
                    ItemVisual v;
                    var botao = CriarBotao(dica, nome, caminho, out v);
                    v.Caminho = caminho;
                    v.Chave = chave;
                    string ch = chave;
                    botao.MouseLeftButtonUp += (s, e) =>
                    {
                        e.Handled = true;
                        var hs = JanelasDe(j => j.Chave == ch);
                        if (hs.Count > 1) SeletorJanelas.Alternar(botao, Monitor, tema, nome, caminho, hs);
                        else Janelas.Ciclar(hs);
                    };
                    botao.MouseRightButtonUp += (s, e) => { e.Handled = true; MenuDoAberto(nome, caminho, ch, botao); };
                    botao.MouseDown += (s, e) =>
                    {
                        if (e.ChangedButton != MouseButton.Middle || caminho == null) return;
                        e.Handled = true;
                        Abrir.Executar(caminho);
                    };
                    if (caminho != null) ReceberArquivos(botao, v, caminho);
                    abertos.Add(v);
                    painelAbertos.Children.Add(botao);
                }
            }

            // Pontinhos: branco = aberto, laranja = pedindo atencao
            foreach (var iv in itens)
            {
                string cam = iv.Caminho;
                bool aberto = janelas.Any(j => Janelas.Corresponde(cam, j.Caminho));
                iv.Ponto.Visibility = aberto ? Visibility.Visible : Visibility.Hidden;
                iv.Ponto.Background = atencao.Any(a => Janelas.Corresponde(cam, a)) ? Laranja : tema.Ponto;
            }
            foreach (var iv in abertos)
            {
                iv.Ponto.Visibility = Visibility.Visible;
                iv.Ponto.Background = iv.Caminho != null && atencao.Contains(iv.Caminho) ? Laranja : tema.Ponto;
            }
        }

        public void Mostrar()
        {
            JanelaUtil.SemAtivacao(Janela);
            // Mesmo tamanho visual em todos os monitores, mesmo com escalas diferentes
            fatorTela = Native.FatorDoMonitor(Monitor, JanelaUtil.Escala(Janela));
            encolher.ScaleX = encolher.ScaleY = fatorTela;
            monitorAbaixo = Tela.Listar().Any(t => t.Area.top == area.bottom && t.Area.left < area.right && t.Area.right > area.left);
            Barra = new AppBar(Janela, AppBar.BASE, Math.Ceiling(alturaReservada * fatorTela), folga * fatorTela, "Dock", area);
            IntPtr h = JanelaUtil.Handle(Janela);
            HwndSource.FromHwnd(h).AddHook(WndProc);
            Barra.Registrar();
            // Avisos do Windows sobre janelas abertas, fechadas e piscando (pedindo atencao)
            msgShellHook = Native.RegisterWindowMessage("SHELLHOOK");
            Native.RegisterShellHookWindow(h);
            Janela.Show();
            AtualizarIndicadores();
        }

        public void Encerrar()
        {
            try { Native.DeregisterShellHookWindow(JanelaUtil.Handle(Janela)); } catch { }
        }

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (Barra != null && msg == (int)Barra.MsgCallback && wParam.ToInt64() == 1) Barra.Posicionar();
            else if (msgShellHook != 0 && msg == (int)msgShellHook)
            {
                long codigo = wParam.ToInt64();
                if (codigo == 1 || codigo == 2) // janela criada / fechada
                {
                    atualizarEmBreve.Stop();
                    atualizarEmBreve.Start();
                }
                else if (codigo == 0x8006) // HSHELL_FLASH: o app esta pedindo atencao
                {
                    string exe = Janelas.CaminhoDaJanela(lParam);
                    if (exe != null && !atencao.Contains(exe))
                    {
                        atencao.Add(exe);
                        var v = ItemDoPrograma(exe);
                        if (v == null) AtualizarIndicadores();
                        v = ItemDoPrograma(exe);
                        Pular(v, 3);
                        AtualizarIndicadores();
                    }
                }
            }
            return IntPtr.Zero;
        }

        bool reservaForcada;
    }
}
