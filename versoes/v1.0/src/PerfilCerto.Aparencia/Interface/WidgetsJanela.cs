using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;

namespace MacShell
{
    class WidgetsJanela
    {
        const double Pequeno = 170, Espaco = 14, AlturaGrafico = 42;
        const int Historico = 60;
        readonly Tema tema;
        readonly Sensores sensores = new Sensores();
        public Window Janela;
        IntPtr hwnd;

        readonly List<double> histCpu = new List<double>(), histMem = new List<double>(), histGpu = new List<double>(),
                              histDisco = new List<double>(), histDown = new List<double>(), histUp = new List<double>();
        TextBlock cpuValor, cpuSub, memValor, memSub, gpuValor, gpuSub, discoValor, discoSub, downValor, upValor;
        Grafico grafCpu, grafMem, grafGpu, grafDisco, grafDown, grafUp;
        int pulos;
        System.Windows.Shapes.Path arcoMem;

        readonly SolidColorBrush alerta, critico;

        static SolidColorBrush Pincel(Color c)
        {
            var x = new SolidColorBrush(c);
            x.Freeze();
            return x;
        }

        string ArquivoPosicao { get { return Path.Combine(Programa.Pasta, "widgets_posicao.txt"); } }

        public WidgetsJanela(ShellMac shell, Tema tema)
        {
            this.tema = tema;
            alerta = Pincel(tema.Laranja);
            critico = Pincel(tema.Vermelho);
            Janela = JanelaUtil.Nova("MacShell Widgets", Brushes.Transparent);
            Janela.Topmost = false;
            Janela.SizeToContent = SizeToContent.WidthAndHeight;

            var grade = new Grid();
            for (int i = 0; i < 2; i++) grade.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            for (int i = 0; i < 3; i++) grade.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            grafCpu = new Grafico(tema.Azul, Pequeno - 32, AlturaGrafico);
            grafMem = new Grafico(tema.Roxo, Pequeno - 32, AlturaGrafico);
            grafGpu = new Grafico(tema.Verde, Pequeno - 32, AlturaGrafico);
            grafDisco = new Grafico(tema.Laranja, Pequeno - 32, AlturaGrafico);
            grafDown = new Grafico(tema.Ciano, Pequeno * 2 + Espaco - 32, 48);
            grafUp = new Grafico(tema.Rosa, Pequeno * 2 + Espaco - 32, 48);

            Colocar(grade, CartaoSimples("CPU", tema.Azul, grafCpu, null, out cpuValor, out cpuSub), 0, 0, 1);
            Colocar(grade, CartaoSimples("MEMÓRIA", tema.Roxo, grafMem, AnelMemoria(), out memValor, out memSub), 0, 1, 1);
            Colocar(grade, CartaoSimples("GPU", tema.Verde, grafGpu, null, out gpuValor, out gpuSub), 1, 0, 1);
            Colocar(grade, CartaoSimples("DISCO", tema.Laranja, grafDisco, null, out discoValor, out discoSub), 1, 1, 1);
            Colocar(grade, CartaoRede(), 2, 0, 2);
            discoSub.Text = "Tempo ativo";

            grade.Background = Brushes.Transparent;
            grade.MouseLeftButtonDown += (s, e) =>
            {
                // Arrastar move os widgets; um clique simples abre o Gerenciador de Tarefas
                double l = Janela.Left, t = Janela.Top;
                try { Janela.DragMove(); } catch { }
                if (Math.Abs(Janela.Left - l) > 3 || Math.Abs(Janela.Top - t) > 3) SalvarPosicao();
                else Abrir.Executar("taskmgr.exe");
            };
            grade.MouseRightButtonUp += (s, e) =>
            {
                e.Handled = true;
                var cm = new ContextMenu();
                cm.Items.Add(ShellMac.Mi("Abrir o Gerenciador de Tarefas", () => Abrir.Executar("taskmgr.exe")));
                cm.Items.Add(ShellMac.Mi("Voltar os widgets para o canto", () => { try { File.Delete(ArquivoPosicao); } catch { } Posicionar(); }));
                cm.Items.Add(new Separator());
                shell.AdicionarMenuGeral(cm);
                cm.PlacementTarget = grade;
                cm.Placement = PlacementMode.MousePoint;
                cm.IsOpen = true;
            };
            grade.ToolTip = "Clique para abrir o Gerenciador de Tarefas. Arraste para mover.";
            ToolTipService.SetInitialShowDelay(grade, 1200);
            Janela.Content = grade;
        }

        static void Colocar(Grid g, UIElement e, int linha, int coluna, int colunas)
        {
            Grid.SetRow(e, linha);
            Grid.SetColumn(e, coluna);
            Grid.SetColumnSpan(e, colunas);
            g.Children.Add(e);
        }

        Border Cartao(double largura, UIElement conteudo)
        {
            return new Border
            {
                Width = largura,
                Height = Pequeno,
                CornerRadius = new CornerRadius(22),
                Background = tema.FundoWidget,
                BorderBrush = tema.Borda,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16, 14, 16, 12),
                Margin = new Thickness(0, 0, Espaco, Espaco),
                Child = conteudo
            };
        }

        static TextBlock Rotulo(string texto, Color cor)
        {
            return new TextBlock
            {
                Text = texto,
                FontFamily = Estilo.Fonte,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = Pincel(cor)
            };
        }

        TextBlock Numero(double tamanho)
        {
            var tb = new TextBlock
            {
                FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
                FontSize = tamanho,
                FontWeight = FontWeights.SemiBold,
                Foreground = tema.Texto
            };
            // Algarismos de largura fixa: o numero nao "pula" a cada atualizacao
            System.Windows.Documents.Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular);
            return tb;
        }

        TextBlock Secundario()
        {
            var tb = new TextBlock { FontFamily = Estilo.Fonte, FontSize = 12, Foreground = tema.TextoFraco, TextTrimming = TextTrimming.CharacterEllipsis };
            System.Windows.Documents.Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular);
            return tb;
        }

        // Todos os cartoes pequenos seguem o mesmo molde: rotulo, numero grande, linha de detalhe e grafico
        UIElement CartaoSimples(string titulo, Color cor, Grafico grafico, UIElement extra, out TextBlock valor, out TextBlock sub)
        {
            var p = new DockPanel { LastChildFill = false };
            var topo = new StackPanel();
            topo.Children.Add(Rotulo(titulo, cor));
            var linhaNumero = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 2, 0, 0) };
            if (extra != null)
            {
                DockPanel.SetDock(extra, Dock.Right);
                linhaNumero.Children.Add(extra);
            }
            valor = Numero(36);
            linhaNumero.Children.Add(valor);
            topo.Children.Add(linhaNumero);
            sub = Secundario();
            topo.Children.Add(sub);
            DockPanel.SetDock(topo, Dock.Top);
            p.Children.Add(topo);
            DockPanel.SetDock(grafico.Area, Dock.Bottom);
            p.Children.Add(grafico.Area);
            return Cartao(Pequeno, p);
        }

        UIElement AnelMemoria()
        {
            var anel = new Grid { Width = 36, Height = 36, VerticalAlignment = VerticalAlignment.Center };
            anel.Children.Add(new System.Windows.Shapes.Ellipse { Stroke = tema.Borda, StrokeThickness = 5 });
            arcoMem = new System.Windows.Shapes.Path
            {
                Stroke = Pincel(tema.Roxo),
                StrokeThickness = 5,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Margin = new Thickness(2.5)
            };
            anel.Children.Add(arcoMem);
            return anel;
        }

        UIElement CartaoRede()
        {
            var p = new DockPanel { LastChildFill = false };
            var rot = Rotulo("REDE", tema.Ciano);
            DockPanel.SetDock(rot, Dock.Top);
            p.Children.Add(rot);

            var colunas = new Grid { Margin = new Thickness(0, 2, 0, 0) };
            colunas.ColumnDefinitions.Add(new ColumnDefinition());
            colunas.ColumnDefinitions.Add(new ColumnDefinition());
            var baixa = new StackPanel();
            downValor = Numero(28);
            baixa.Children.Add(downValor);
            baixa.Children.Add(Legenda("\u2193 Download", tema.Ciano));
            var sobe = new StackPanel();
            upValor = Numero(28);
            sobe.Children.Add(upValor);
            sobe.Children.Add(Legenda("\u2191 Upload", tema.Rosa));
            Grid.SetColumn(sobe, 1);
            colunas.Children.Add(baixa);
            colunas.Children.Add(sobe);
            DockPanel.SetDock(colunas, Dock.Top);
            p.Children.Add(colunas);

            var graficos = new Grid { VerticalAlignment = VerticalAlignment.Bottom };
            graficos.Children.Add(grafDown.Area);
            graficos.Children.Add(grafUp.Area);
            DockPanel.SetDock(graficos, Dock.Bottom);
            p.Children.Add(graficos);
            return Cartao(Pequeno * 2 + Espaco, p);
        }

        TextBlock Legenda(string texto, Color cor)
        {
            return new TextBlock { Text = texto, FontFamily = Estilo.Fonte, FontSize = 12, Foreground = Pincel(cor) };
        }

        public void Mostrar()
        {
            JanelaUtil.SemAtivacao(Janela);
            hwnd = JanelaUtil.Handle(Janela);
            HwndSource.FromHwnd(hwnd).AddHook(WndProc);
            Atualizar();
            Janela.Show();
            Posicionar();
            Native.SetWindowPos(hwnd, (IntPtr)1, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // HWND_BOTTOM
        }

        public void Posicionar()
        {
            Janela.UpdateLayout();
            double l, t;
            if (!LerPosicao(out l, out t))
            {
                var area = SystemParameters.WorkArea;
                l = area.Right - Janela.ActualWidth - 10;
                t = area.Top + 24;
            }
            // Se a posicao salva ficou fora das telas (monitor desligado), volta para o canto
            double esc = JanelaUtil.Escala(Janela);
            int cx = (int)((l + Janela.ActualWidth / 2) * esc), cy = (int)((t + 40) * esc);
            bool dentro = Tela.Listar().Any(m => cx >= m.Trabalho.left && cx < m.Trabalho.right && cy >= m.Trabalho.top && cy < m.Trabalho.bottom);
            if (!dentro)
            {
                var area = SystemParameters.WorkArea;
                l = area.Right - Janela.ActualWidth - 10;
                t = area.Top + 24;
            }
            Janela.Left = l;
            Janela.Top = t;
        }

        bool LerPosicao(out double l, out double t)
        {
            l = t = 0;
            try
            {
                if (!File.Exists(ArquivoPosicao)) return false;
                var p = File.ReadAllText(ArquivoPosicao).Split(';');
                return p.Length == 2 &&
                       double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out l) &&
                       double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out t);
            }
            catch { return false; }
        }

        void SalvarPosicao()
        {
            try { File.WriteAllText(ArquivoPosicao, Janela.Left.ToString(CultureInfo.InvariantCulture) + ";" + Janela.Top.ToString(CultureInfo.InvariantCulture)); }
            catch { }
        }

        // Mantem os widgets sempre no fundo, junto da area de trabalho
        IntPtr WndProc(IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == 0x0046) // WM_WINDOWPOSCHANGING
            {
                var wp = (Native.WINDOWPOS)Marshal.PtrToStructure(lParam, typeof(Native.WINDOWPOS));
                if ((wp.flags & 0x0004) == 0) // sem SWP_NOZORDER
                {
                    wp.hwndInsertAfter = (IntPtr)1;
                    Marshal.StructureToPtr(wp, lParam, false);
                }
            }
            return IntPtr.Zero;
        }

        static void Guardar(List<double> h, double v)
        {
            h.Add(v);
            while (h.Count > Historico) h.RemoveAt(0);
        }

        // Sempre em KB/s ou MB/s, para o numero nao trocar de unidade o tempo todo
        static string Taxa(double bytesPorSeg)
        {
            double kb = bytesPorSeg / 1024;
            if (kb >= 1000) return (kb / 1024).ToString("0.0", Estilo.PtBr) + " MB/s";
            return kb.ToString("0", Estilo.PtBr) + " KB/s";
        }

        static Geometry Arco(double pct, double raio)
        {
            pct = Math.Max(0.001, Math.Min(99.999, pct));
            double ang = pct / 100 * 2 * Math.PI;
            var c = new Point(raio, raio);
            var ini = new Point(c.X, c.Y - raio);
            var fim = new Point(c.X + raio * Math.Sin(ang), c.Y - raio * Math.Cos(ang));
            var fig = new PathFigure { StartPoint = ini };
            fig.Segments.Add(new ArcSegment(fim, new Size(raio, raio), 0, pct > 50, SweepDirection.Clockwise, true));
            var g = new PathGeometry();
            g.Figures.Add(fig);
            g.Freeze();
            return g;
        }

        // Laranja acima de 80%, vermelho acima de 95%
        Brush CorCarga(double pct)
        {
            if (pct >= 95) return critico;
            if (pct >= 80) return alerta;
            return tema.Texto;
        }

        // Um programa maximizado na tela dos widgets: ninguém os vê, então não vale medir nem redesenhar
        bool Cobertos => Janelas.AtrasDeMaximizada(hwnd);
        bool parado;

        public void AoRelogio(bool telaCheia)
        {
            if (telaCheia || Cobertos) { parado = true; return; }
            if (parado)
            {
                // O Windows calcula a média desde a última coleta: esta só marca o ponto de partida, senão a
                // média da pausa inteira apareceria como o valor de agora
                parado = false;
                sensores.Ler(true);
                return;
            }
            Atualizar();
        }

        public void Atualizar()
        {
            // Com o PerfilCerto aberto, a placa NVIDIA e as temperaturas vem dele (ele ja mede tudo isso)
            var pc = CanalPerfilCerto.Atual;
            // Durante um teste ou troca de perfil do PerfilCerto, atualiza a cada 6 s para nao atrapalhar a medicao
            if (pc != null && pc.Ocupado && ++pulos % 3 != 0) return;
            bool nvidiaPeloPerfilCerto = pc != null && pc.GpuEstado == "ligada" && pc.GpuUso.HasValue;
            sensores.Ler(!nvidiaPeloPerfilCerto);
            var pt = Estilo.PtBr;
            var s = sensores;

            cpuValor.Text = s.Cpu.ToString("0", pt) + "%";
            cpuValor.Foreground = CorCarga(s.Cpu);
            string ghz = s.CpuGHz > 0 ? s.CpuGHz.ToString("0.00", pt) + " GHz" : "";
            if (pc != null && pc.CpuTemp.HasValue) ghz = pc.CpuTemp.Value.ToString("0", pt) + " \u00B0C" + (ghz.Length > 0 ? " \u00B7 " + ghz : "");
            cpuSub.Text = ghz;
            Guardar(histCpu, s.Cpu);
            grafCpu.Desenhar(histCpu, Historico, 100);

            memValor.Text = s.MemPct.ToString("0", pt) + "%";
            memValor.Foreground = CorCarga(s.MemPct);
            memSub.Text = s.MemUsadaGB.ToString("0.0", pt) + " de " + s.MemTotalGB.ToString("0.0", pt) + " GB";
            arcoMem.Data = Arco(s.MemPct, 15.5);
            Guardar(histMem, s.MemPct);
            grafMem.Desenhar(histMem, Historico, 100);

            double gpu = s.Gpu;
            if (nvidiaPeloPerfilCerto)
            {
                gpu = pc.GpuUso.Value;
                string sub = pc.GpuTemp.HasValue ? pc.GpuTemp.Value.ToString("0", pt) + " \u00B0C" : "NVIDIA";
                if (pc.VramMb.HasValue && pc.VramTotalMb.HasValue)
                    sub += " \u00B7 " + (pc.VramMb.Value / 1024).ToString("0.0", pt) + " de " + (pc.VramTotalMb.Value / 1024).ToString("0", pt) + " GB";
                gpuSub.Text = sub;
            }
            else if (pc != null && pc.GpuEstado == "desligada") gpuSub.Text = "NVIDIA desligada (Eco)";
            else if (s.VramTotalGB > 0 && s.VramUsadaGB < 0.05) gpuSub.Text = "NVIDIA em repouso";
            else if (s.VramTotalGB > 0) gpuSub.Text = "VRAM " + s.VramUsadaGB.ToString("0.0", pt) + " de " + s.VramTotalGB.ToString("0", pt) + " GB";
            else gpuSub.Text = "VRAM " + s.VramUsadaGB.ToString("0.0", pt) + " GB";
            gpuValor.Text = gpu.ToString("0", pt) + "%";
            gpuValor.Foreground = CorCarga(gpu);
            Guardar(histGpu, gpu);
            grafGpu.Desenhar(histGpu, Historico, 100);

            discoValor.Text = s.Disco.ToString("0", pt) + "%";
            discoValor.Foreground = CorCarga(s.Disco);
            Guardar(histDisco, s.Disco);
            grafDisco.Desenhar(histDisco, Historico, 100);

            downValor.Text = Taxa(s.RedeDown);
            upValor.Text = Taxa(s.RedeUp);
            Guardar(histDown, s.RedeDown);
            Guardar(histUp, s.RedeUp);
            double maxRede = Math.Max(65536, Math.Max(histDown.Max(), histUp.Max()));
            grafDown.Desenhar(histDown, Historico, maxRede);
            grafUp.Desenhar(histUp, Historico, maxRede);
        }

        public void Visivel(bool v)
        {
            if (v) Janela.Show(); else Janela.Hide();
        }

        public void Fechar() { sensores.Fechar(); }
    }
}
