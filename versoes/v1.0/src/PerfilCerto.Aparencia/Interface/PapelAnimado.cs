using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace MacShell
{
    // ------------------------------------------------------------------ Papel de parede animado
    // Um vídeo em loop atrás dos ícones da área de trabalho, uma janela por monitor, sem som.
    // Para quando ninguém vê (vídeo em tela cheia, janela maximizada naquele monitor) e para
    // economizar (tela bloqueada ou apagada, na bateria, no perfil Economia e durante os testes do
    // PerfilCerto): fica o quadro parado. Roda num processo próprio, que fecha com um jogo aberto ou com tudo coberto (ProcessoDoPapel).
    // Atrás dos ícones: no Windows 11 24H2 em diante, filha do Progman logo abaixo do SHELLDLL_DefView;
    // antes, filha do WorkerW que o Progman cria ao receber a mensagem 0x052C.
    class PapelAnimado
    {
        const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
        const long WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_POPUP = 0x80000000, WS_CAPTION = 0x00C00000, WS_THICKFRAME = 0x00040000,
                   WS_DISABLED = 0x08000000, WS_EX_TRANSPARENT = 0x20, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000,
                   WS_EX_LAYERED = 0x80000, WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
        const uint SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;

        // Reabrir o vídeo depois de um jogo não pode tirar o foco do programa em uso
        sealed class Moldura : System.Windows.Forms.Form { protected override bool ShowWithoutActivation => true; }

        // Um tocador por tela. Pouco antes do fim ele volta ao primeiro quadro ainda tocando: esperar o fim
        // (MediaEnded) congela a imagem por 115 a 145 ms; antes dele, 66 a 96 ms, perto dos 51 a 83 ms de
        // quando havia um segundo tocador à espera, que custava uns 310 MB por tela (medido em 22/12/2026).
        class Tela1 { public IntPtr Monitor; public Native.RECT Area; public Window Janela; public System.Windows.Forms.Form Forma; public MediaElement Video; public DispatcherTimer Emenda; public IntPtr Hwnd, Interna; public bool Pausado; }

        readonly string video;
        readonly bool pausarNaBateria;
        readonly List<Tela1> telas = new List<Tela1>();
        IntPtr pai, defView;
        bool layoutNovo;
        string assinatura = "";
        DateTime ultimaVerificacao = DateTime.MinValue;
        IntPtr telaCheia;
        VigiaDaTela vigia;

        // Quanto antes do fim o vídeo volta ao começo: um quadro e meio a 30 por segundo
        internal static readonly TimeSpan AntesDoFim = TimeSpan.FromMilliseconds(50);
        // Se o vídeo travar perto do fim, o relógio da emenda não dispara sem parar
        internal static readonly TimeSpan EsperaMinima = TimeSpan.FromMilliseconds(15);

        public PapelAnimado(string video, bool pausarNaBateria)
        {
            this.video = video;
            this.pausarNaBateria = pausarNaBateria;
        }

        public void Iniciar()
        {
            vigia = new VigiaDaTela();
            vigia.Mudou += AoMudarATela;
            if (!File.Exists(video)) { Programa.Log("Papel animado: o vídeo não existe: " + video); return; }
            Montar();
        }

        // Cria uma janela por monitor atrás dos ícones
        void Montar()
        {
            Desmontar(false);
            pai = AcharPai(out defView, out layoutNovo);
            if (pai == IntPtr.Zero) { Programa.Log("Papel animado: não achei a área de trabalho do Explorador"); return; }
            var lista = Tela.Listar();
            assinatura = Assinatura(lista);
            foreach (var t in lista)
            {
                try { telas.Add(Criar(t)); }
                catch (Exception ex) { Programa.Log("Papel animado: " + ex.Message); }
            }
            Programa.Log("Papel animado: " + Path.GetFileName(video) + " em " + telas.Count + " tela(s), " + (layoutNovo ? "24H2+" : "clássico"));
            var diag = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            diag.Tick += (s, e) => { diag.Stop(); Registrar(); };
            diag.Start();
        }

        static string Assinatura(List<Tela> lista) =>
            string.Join(";", lista.Select(t => t.Area.left + "," + t.Area.top + "," + t.Area.right + "," + t.Area.bottom));

        // Duas janelas por tela: uma moldura WinForms, filha da área de trabalho (em camadas no 24H2+, que é
        // o que o Windows exige ali), e dentro dela a janela WPF do vídeo, como filha comum. Testado no PC:
        // o WPF perde WS_EX_LAYERED e some quando é ele a filha direta; dentro da moldura, aparece.
        Tela1 Criar(Tela t) => CriarForma(t);


        Window JanelaDoVideo(MediaElement m)
        {
            var grade = new Grid { Background = Brushes.Black };
            grade.Children.Add(m);
            return new Window
            {
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false,
                Background = Brushes.Black, Content = grade, Title = "MacShell Papel Animado",
                Left = -32000, Top = -32000, Width = 16, Height = 16,
            };
        }

        void Iniciar(Tela1 item)
        {
            item.Emenda = new DispatcherTimer(DispatcherPriority.Normal);
            item.Emenda.Tick += (s, e) => { if (EsperaAteEmenda(item.Video, item.Video.Position) == TimeSpan.Zero) VoltarAoComeco(item); else AgendarEmenda(item, item.Video.Position); };
            item.Video.MediaOpened += (s, e) => AgendarEmenda(item, item.Video.Position);
            item.Video.MediaEnded += (s, e) => VoltarAoComeco(item);     // reserva: o relógio atrasou ou o vídeo não diz a duração
            Posicionar(item);
            item.Video.Play();
        }

        // Transforma uma janela de topo em filha sem foco, sem clique e fora do Alt+Tab. Em camadas
        // (opacidade total, antes do SetParent) quando a mãe é o Progman do 24H2+.
        static void VirarFilha(IntPtr filho, IntPtr dono, bool emCamadas)
        {
            long ex = (long)Native.GetWindowLongPtr(filho, GWL_EXSTYLE);
            ex = (ex & ~WS_EX_APPWINDOW) | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
            if (emCamadas) ex |= WS_EX_LAYERED;
            Native.SetWindowLongPtr(filho, GWL_EXSTYLE, (IntPtr)ex);
            if (emCamadas) Native.SetLayeredWindowAttributes(filho, 0, 255, 2);   // LWA_ALPHA
            Native.SetParent(filho, dono);
            long estilo = (long)Native.GetWindowLongPtr(filho, GWL_STYLE);
            Native.SetWindowLongPtr(filho, GWL_STYLE, (IntPtr)((estilo & ~(WS_POPUP | WS_CAPTION | WS_THICKFRAME)) | WS_CHILD | WS_VISIBLE | WS_DISABLED));
        }

                Tela1 CriarForma(Tela t)
        {
            var f = new Moldura
            {
                FormBorderStyle = System.Windows.Forms.FormBorderStyle.None, ShowInTaskbar = false,
                StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new System.Drawing.Point(-32000, -32000),
                BackColor = System.Drawing.Color.Black,
            };
            f.Show();
            VirarFilha(f.Handle, pai, layoutNovo);
            var m = Tocador();
            var w = JanelaDoVideo(m);
            w.Show();
            var hw = new WindowInteropHelper(w).Handle;
            VirarFilha(hw, f.Handle, false);
            var item = new Tela1 { Monitor = t.H, Area = t.Area, Forma = f, Janela = w, Hwnd = f.Handle, Interna = hw, Video = m };
            Iniciar(item);
            return item;
        }

        MediaElement Tocador()
        {
            var m = new MediaElement
            {
                Source = new Uri(video), Stretch = Stretch.UniformToFill, IsMuted = true, IsHitTestVisible = false,
                LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Manual, ScrubbingEnabled = true,
            };
            m.MediaFailed += (s, e) => Programa.Log("Papel animado: o Windows não tocou o vídeo: " + e.ErrorException.Message);
            return m;
        }

        // O último quadro do vídeo emenda no primeiro
        static void VoltarAoComeco(Tela1 t)
        {
            t.Video.Position = TimeSpan.Zero;
            if (!t.Pausado) t.Video.Play();
            AgendarEmenda(t, TimeSpan.Zero);
        }

        // Um relógio que dispara uma vez por volta do vídeo, não uma checagem repetida. A posição vem de
        // quem chama: logo depois de uma busca, MediaElement.Position responde 0 por um instante.
        static void AgendarEmenda(Tela1 t, TimeSpan posicao)
        {
            t.Emenda.Stop();
            TimeSpan? espera = EsperaAteEmenda(t.Video, posicao);
            if (t.Pausado || espera == null) return;
            t.Emenda.Interval = espera.Value;
            t.Emenda.Start();
        }

        static TimeSpan? EsperaAteEmenda(MediaElement m, TimeSpan posicao) =>
            m.NaturalDuration.HasTimeSpan ? EsperaAteEmenda(m.NaturalDuration.TimeSpan, posicao) : null;

        // Quanto falta para a emenda; zero: é agora; null: vídeo curto demais, fica com o MediaEnded
        internal static TimeSpan? EsperaAteEmenda(TimeSpan duracao, TimeSpan posicao)
        {
            if (duracao < TimeSpan.FromSeconds(1)) return null;
            TimeSpan falta = duracao - AntesDoFim - posicao;
            if (falta <= TimeSpan.Zero) return TimeSpan.Zero;
            return falta > EsperaMinima ? falta : EsperaMinima;
        }

        // A área do monitor, em coordenadas da janela-mãe (que começa no canto da área virtual)
        void Posicionar(Tela1 t)
        {
            var r = t.Area;
            Native.MapWindowPoints(IntPtr.Zero, pai, ref r, 2);
            // 24H2+: logo abaixo da camada dos ícones; clássico: no topo do WorkerW
            IntPtr depois = layoutNovo && defView != IntPtr.Zero ? defView : IntPtr.Zero;
            if (t.Interna != IntPtr.Zero)
                Native.SetWindowPos(t.Interna, IntPtr.Zero, 0, 0, r.right - r.left, r.bottom - r.top, SWP_NOACTIVATE | SWP_SHOWWINDOW | 0x0004);
            Native.SetWindowPos(t.Hwnd, depois, r.left, r.top, r.right - r.left, r.bottom - r.top, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }

        static IntPtr AcharPai(out IntPtr defView, out bool novo)
        {
            defView = IntPtr.Zero;
            novo = false;
            IntPtr progman = Native.FindWindow("Progman", null);
            if (progman == IntPtr.Zero) return IntPtr.Zero;
            IntPtr r;
            Native.SendMessageTimeout(progman, 0x052C, (IntPtr)0xD, (IntPtr)1, 0, 1000, out r);
            if (Native.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null) == IntPtr.Zero && !ExisteWorkerComIcones())
                Native.SendMessageTimeout(progman, 0x052C, IntPtr.Zero, IntPtr.Zero, 0, 1000, out r);   // jeito antigo
            IntPtr dv = Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            bool elevada = ((long)Native.GetWindowLongPtr(progman, GWL_EXSTYLE) & WS_EX_NOREDIRECTIONBITMAP) != 0;
            IntPtr wallWorker = Native.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
            if (dv != IntPtr.Zero && (elevada || wallWorker != IntPtr.Zero))
            {
                defView = dv;
                novo = true;
                // o WorkerW do papel de parede do Windows fica embaixo de tudo
                if (wallWorker != IntPtr.Zero) Native.SetWindowPos(wallWorker, (IntPtr)1, 0, 0, 0, 0, 0x0001 | 0x0002 | SWP_NOACTIVATE);
                return progman;
            }
            IntPtr worker = IntPtr.Zero;
            Native.EnumWindows((h, l) =>
            {
                if (Native.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                    worker = Native.FindWindowEx(IntPtr.Zero, h, "WorkerW", null);
                return true;
            }, IntPtr.Zero);
            return worker;
        }

        static bool ExisteWorkerComIcones()
        {
            bool achou = false;
            Native.EnumWindows((h, l) =>
            {
                if (Native.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero && Classe(h) == "WorkerW") achou = true;
                return true;
            }, IntPtr.Zero);
            return achou;
        }

        static string Classe(IntPtr h)
        {
            var sb = new StringBuilder(64);
            Native.GetClassName(h, sb, sb.Capacity);
            return sb.ToString();
        }

        // Para diagnóstico: como ficaram as janelas da área de trabalho (de cima para baixo)
        void Registrar()
        {
            try
            {
                var linhas = new StringBuilder("Papel animado, diagnóstico: pai=" + Classe(pai) + " " + pai.ToInt64().ToString("X"));
                for (IntPtr h = Native.GetWindow(pai, 5); h != IntPtr.Zero; h = Native.GetWindow(h, 2))   // GW_CHILD, GW_HWNDNEXT
                {
                    Native.RECT r;
                    Native.GetWindowRect(h, out r);
                    bool nossa = telas.Any(t => t.Hwnd == h);
                    linhas.Append("\n   " + (nossa ? "* " : "  ") + Classe(h) + " " + h.ToInt64().ToString("X") + " (" + r.left + "," + r.top + ")-(" + r.right + "," + r.bottom + ")" +
                                  (Native.IsWindowVisible(h) ? "" : " oculta") + " ex=" + Native.GetWindowLong(h, -20).ToString("X"));
                }
                foreach (var t in telas)
                {
                    Native.RECT r;
                    Native.GetWindowRect(t.Hwnd, out r);
                    linhas.Append("\n   tela " + t.Area.left + "," + t.Area.top + ": janela (" + r.left + "," + r.top + ")-(" + r.right + "," + r.bottom + ")" +
                                  " visível=" + Native.IsWindowVisible(t.Hwnd) + " filha de " + Classe(Native.GetParent(t.Hwnd)) +
                                  " conteúdo=" + (t.Interna != IntPtr.Zero && Native.IsWindowVisible(t.Interna) ? "visível" : "oculto") + " vídeo=" + (t.Video.HasVideo ? t.Video.NaturalVideoWidth + "x" + t.Video.NaturalVideoHeight : "não carregou"));
                }
                Programa.Log(linhas.ToString());
            }
            catch (Exception ex) { Programa.Log("Papel animado, diagnóstico: " + ex.Message); }
        }


        /// <summary>
        /// A cada segundo, pelo processo do vídeo. Reconstrói se o Explorador reiniciou ou os monitores mudaram,
        /// e pausa ou volta a tocar cada tela.
        /// </summary>
        public void Atualizar(IntPtr monitorTelaCheia)
        {
            if (DateTime.Now - ultimaVerificacao < TimeSpan.FromSeconds(2)) return;
            ultimaVerificacao = DateTime.Now;
            telaCheia = monitorTelaCheia;
            if (telas.Count == 0 || !Native.IsWindow(pai) || telas.Any(t => !Native.IsWindow(t.Hwnd)) || Assinatura(Tela.Listar()) != assinatura)
            {
                if (File.Exists(video)) Montar();
                return;
            }
            if (layoutNovo) BaixarFundo();
            AplicarPausas();
        }

        // Ao trocar o papel de parede, o Windows cria outra camada (WorkerW) por cima do vídeo: aparece a
        // imagem comum e o vídeo parece pausado (visto em 23/12/2026). Volta com ela para baixo de tudo.
        void BaixarFundo()
        {
            foreach (IntPtr fundo in FundosPorCima(telas.Select(t => t.Hwnd), "WorkerW"))
            {
                bool ok = Native.SetWindowPos(fundo, (IntPtr)1, 0, 0, 0, 0, 0x0001 | 0x0002 | SWP_NOACTIVATE);   // HWND_BOTTOM
                Programa.Log("Papel animado: o Windows pôs o papel de parede por cima do vídeo; " + (ok ? "de volta para baixo" : "não consegui baixar"));
            }
        }

        // As camadas do papel de parede do Windows que estão acima de alguma destas janelas irmãs
        internal static HashSet<IntPtr> FundosPorCima(IEnumerable<IntPtr> janelas, string classe)
        {
            var fundos = new HashSet<IntPtr>();
            foreach (IntPtr janela in janelas)
                for (IntPtr h = Native.GetWindow(janela, 3); h != IntPtr.Zero; h = Native.GetWindow(h, 3))   // GW_HWNDPREV
                    if (Classe(h) == classe) fundos.Add(h);
            return fundos;
        }

        // Aviso do Windows (bloqueou, apagou): pausa ou volta na hora, sem esperar a próxima verificação
        void AoMudarATela()
        {
            try { AplicarPausas(); }
            catch (Exception ex) { Programa.Log("Papel animado, tela bloqueada ou apagada: " + ex); }
        }

        void AplicarPausas()
        {
            string motivoGeral = MotivoParaPausar();
            var cobertos = Janelas.MonitoresCobertos();
            foreach (var t in telas)
            {
                string motivo = motivoGeral ?? (t.Monitor == telaCheia ? "tela cheia" : cobertos.Contains(t.Monitor) ? "janela maximizada" : null);
                bool pausar = motivo != null;
                if (pausar == t.Pausado) continue;
                t.Pausado = pausar;
                TimeSpan posicao = t.Video.Position;
                if (pausar) t.Video.Pause(); else Voltar(t.Video);
                AgendarEmenda(t, posicao);
                // Para saber, num vídeo parado, se foi pausa ou o tocador que travou
                Programa.Log("Papel animado, tela " + t.Area.left + "," + t.Area.top + ": " + (pausar ? "pausado (" + motivo + ")" : "tocando"));
            }
        }

        // Depois de um tempo parado (janela maximizada, tela cheia, bateria) o decodificador do Windows
        // pode ter jogado fora os quadros de referência: continuar dali mostra a imagem cinza e
        // quadriculada até o próximo quadro-chave. Buscar a posição atual faz ele decodificar de novo
        // a partir do quadro-chave anterior (os vídeos da galeria têm um a cada 2 s).
        static void Voltar(MediaElement m)
        {
            m.Position = m.Position;
            m.Play();
        }

        // Pausa em todas as telas: tela bloqueada ou apagada, na bateria (se escolhido), no perfil Economia
        // ou com teste do PerfilCerto
        string MotivoParaPausar()
        {
            if (vigia != null && vigia.Bloqueada) return "tela bloqueada";
            if (vigia != null && vigia.Apagada) return "tela apagada";
            Native.SYSTEM_POWER_STATUS ps;
            if (pausarNaBateria && Native.GetSystemPowerStatus(out ps) && ps.ACLineStatus == 0) return "bateria";
            var pc = CanalPerfilCerto.Atual;
            if (pc != null && pc.Perfil == "economia") return "economia";
            if (pc != null && pc.Ocupado) return "teste";
            return null;
        }

        // regravarFundo: só quando a barra fecha, porque regravar troca imagens diferentes por monitor por uma só
        public void Parar(bool regravarFundo)
        {
            try { if (vigia != null) vigia.Dispose(); }
            catch (Exception ex) { Programa.Log("Papel animado, fechar o vigia da tela: " + ex); }   // o papel de parede do Windows tem que voltar
            vigia = null;
            Desmontar(regravarFundo);
        }

        void Desmontar(bool redesenhar)
        {
            foreach (var t in telas)
            {
                if (t.Emenda != null) t.Emenda.Stop();
                try { t.Video.Close(); } catch { }
                try { if (t.Janela != null) t.Janela.Close(); } catch { }
                try { if (t.Forma != null) t.Forma.Close(); } catch { }
            }
            bool havia = telas.Count > 0;
            telas.Clear();
            if (redesenhar && havia)
            {
                // O Windows volta a desenhar o papel de parede de sempre
                var atual = new StringBuilder(520);
                if (Native.SystemParametersInfo(0x73, (uint)atual.Capacity, atual, 0)) Native.SystemParametersInfo(20, 0, atual.ToString(), 0);
            }
        }
    }
}
