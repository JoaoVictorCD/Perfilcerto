using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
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
    // Para quando ninguém vê (jogo ou vídeo em tela cheia, janela maximizada na frente) e para
    // economizar (na bateria, no perfil Economia e durante os testes do PerfilCerto): fica o quadro parado.
    // Atrás dos ícones: no Windows 11 24H2 em diante, filha do Progman logo abaixo do SHELLDLL_DefView;
    // antes, filha do WorkerW que o Progman cria ao receber a mensagem 0x052C.
    class PapelAnimado
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll")] static extern IntPtr SetParent(IntPtr filho, IntPtr pai);
        [DllImport("user32.dll")] static extern int MapWindowPoints(IntPtr de, IntPtr para, ref Native.RECT r, int n);
        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", CharSet = CharSet.Unicode)] static extern bool SpiTexto(uint acao, uint p, StringBuilder valor, uint flags);
        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", CharSet = CharSet.Unicode)] static extern bool SpiDefinir(uint acao, uint p, string valor, uint flags);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetLong(IntPtr h, int i);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetLong(IntPtr h, int i, IntPtr v);
        [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint cor, byte alfa, uint flags);

        const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
        const long WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_POPUP = 0x80000000, WS_CAPTION = 0x00C00000, WS_THICKFRAME = 0x00040000,
                   WS_DISABLED = 0x08000000, WS_EX_TRANSPARENT = 0x20, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000,
                   WS_EX_LAYERED = 0x80000, WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
        const uint SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;

        // Dois tocadores por tela: enquanto um toca, o outro espera parado no primeiro quadro. No fim, o
        // que esperava assume na hora (sem a pausa que o Windows faz ao voltar o vídeo para o começo).
        class Tela1 { public IntPtr Monitor; public Native.RECT Area; public HwndSource Host, Conteudo; public Window Janela; public System.Windows.Forms.Form Forma; public MediaElement A, B, Ativo; public IntPtr Hwnd, Pai, Interna; public bool Pausado; }

        readonly string video;
        readonly bool pausarNaBateria;
        // Jeito de desenhar (config.txt, papel_animado_modo), para testar no PC de cada um:
        // direto-sw (padrão): a janela WPF em camadas, desenhada pelo processador (GDI)
        // direto: a mesma, desenhada pela placa | filha / filha-sw: o vídeo numa filha dentro de um anfitrião em camadas
        // gdi: só um retângulo colorido (WinForms), para ver se o lugar atrás dos ícones aparece
        readonly string modo;
        readonly List<Tela1> telas = new List<Tela1>();
        IntPtr pai, defView;
        bool layoutNovo;
        string assinatura = "";
        DateTime ultimaVerificacao = DateTime.MinValue;

        public PapelAnimado(string video, bool pausarNaBateria, string modo = null)
        {
            this.modo = string.IsNullOrWhiteSpace(modo) ? "direto-sw" : modo.Trim().ToLowerInvariant();
            this.video = video;
            this.pausarNaBateria = pausarNaBateria;
        }

        public void Iniciar()
        {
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
            Programa.Log("Papel animado: " + Path.GetFileName(video) + " em " + telas.Count + " tela(s), " + (layoutNovo ? "24H2+" : "clássico") + ", modo " + modo);
            var diag = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            diag.Tick += (s, e) => { diag.Stop(); Registrar(); };
            diag.Start();
        }

        static string Assinatura(List<Tela> lista) =>
            string.Join(";", lista.Select(t => t.Area.left + "," + t.Area.top + "," + t.Area.right + "," + t.Area.bottom));

        // Duas janelas por tela: o anfitrião, filho da área de trabalho (em camadas no 24H2+, que é o que o
        // Windows exige ali), e dentro dele uma filha comum onde o WPF desenha o vídeo. O WPF não consegue
        // apresentar o que desenha numa janela em camadas criada assim; numa filha comum, consegue.
        Tela1 Criar(Tela t)
        {
            if (modo == "gdi") return CriarGdi(t);
            if (modo == "direto" || modo == "direto-sw") return CriarDireto(t, modo == "direto-sw");
            if (modo == "transparente") return CriarDireto(t, false, true);
            if (modo == "forma" || modo == "forma-sw") return CriarForma(t, modo == "forma-sw");
            if (modo == "worker") return CriarWorker(t);
            return CriarFilha(t, modo == "filha-sw");
        }

        // Prepara uma janela de topo para virar filha da área de trabalho (em camadas no 24H2+)
        void Anexar(IntPtr hwnd, bool camadasDoWpf = false)
        {
            long ex = (long)GetLong(hwnd, GWL_EXSTYLE);
            ex = (ex & ~WS_EX_APPWINDOW) | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
            if (layoutNovo) ex |= WS_EX_LAYERED;
            SetLong(hwnd, GWL_EXSTYLE, (IntPtr)ex);
            // Com AllowsTransparency o próprio WPF já é janela em camadas (UpdateLayeredWindow): não mexer
            if (layoutNovo && !camadasDoWpf) SetLayeredWindowAttributes(hwnd, 0, 255, 2);   // opacidade total, antes de virar filha
            SetParent(hwnd, pai);
            long estilo = (long)GetLong(hwnd, GWL_STYLE);
            SetLong(hwnd, GWL_STYLE, (IntPtr)((estilo & ~(WS_POPUP | WS_CAPTION | WS_THICKFRAME)) | WS_CHILD | WS_VISIBLE | WS_DISABLED));
        }

        // O WPF tira WS_EX_LAYERED de janelas sem AllowsTransparency, e no Progman do 24H2+ só filha
        // em camadas aparece: barra a remoção e reaplica a opacidade quando o estilo muda.
        static IntPtr ManterCamadas(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_STYLECHANGING = 0x7C, WM_STYLECHANGED = 0x7D;
            if ((msg == WM_STYLECHANGING || msg == WM_STYLECHANGED) && (int)(long)wParam == GWL_EXSTYLE)
            {
                if (msg == WM_STYLECHANGING)
                {
                    uint novo = (uint)Marshal.ReadInt32(lParam, 4);
                    if ((novo & WS_EX_LAYERED) == 0) Marshal.WriteInt32(lParam, 4, (int)(novo | (uint)WS_EX_LAYERED));
                }
                else SetLayeredWindowAttributes(hwnd, 0, 255, 2);
            }
            return IntPtr.Zero;
        }

        Window JanelaDoVideo(MediaElement a, MediaElement b)
        {
            b.Opacity = 0;
            var grade = new Grid { Background = Brushes.Black };
            grade.Children.Add(b);
            grade.Children.Add(a);
            return new Window
            {
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false,
                Background = Brushes.Black, Content = grade, Title = "MacShell Papel Animado",
                Left = -32000, Top = -32000, Width = 16, Height = 16,
            };
        }

        void Iniciar(Tela1 item)
        {
            item.A.MediaEnded += (s, e) => Trocar(item);
            item.B.MediaEnded += (s, e) => Trocar(item);
            Posicionar(item);
            item.A.Play();
            item.B.Play(); item.B.Pause(); item.B.Position = TimeSpan.Zero;
        }

        static void VirarFilha(IntPtr filho, IntPtr dono)
        {
            long ex = (long)GetLong(filho, GWL_EXSTYLE);
            SetLong(filho, GWL_EXSTYLE, (IntPtr)((ex & ~WS_EX_APPWINDOW) | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW));
            SetParent(filho, dono);
            long estilo = (long)GetLong(filho, GWL_STYLE);
            SetLong(filho, GWL_STYLE, (IntPtr)((estilo & ~(WS_POPUP | WS_CAPTION | WS_THICKFRAME)) | WS_CHILD | WS_VISIBLE | WS_DISABLED));
        }

        // Moldura WinForms em camadas (a única coisa que o Progman do 24H2+ mostrou) com o WPF dentro, como filha comum
        Tela1 CriarForma(Tela t, bool software)
        {
            var f = new System.Windows.Forms.Form
            {
                FormBorderStyle = System.Windows.Forms.FormBorderStyle.None, ShowInTaskbar = false,
                StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new System.Drawing.Point(-32000, -32000),
                BackColor = System.Drawing.Color.Black,
            };
            f.Show();
            Anexar(f.Handle);
            var a = Tocador(); var b = Tocador();
            var w = JanelaDoVideo(a, b);
            w.Show();
            var hw = new WindowInteropHelper(w).Handle;
            if (software) HwndSource.FromHwnd(hw).CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
            VirarFilha(hw, f.Handle);
            var item = new Tela1 { Monitor = t.H, Area = t.Area, Forma = f, Janela = w, Hwnd = f.Handle, Interna = hw, A = a, B = b, Ativo = a };
            Iniciar(item);
            return item;
        }

        // Dentro do WorkerW (filho do Progman no 24H2+), como filha comum, sem camadas
        Tela1 CriarWorker(Tela t)
        {
            IntPtr worker = IntPtr.Zero;
            for (IntPtr h = Native.GetWindow(pai, 5); h != IntPtr.Zero; h = Native.GetWindow(h, 2))
                if (Classe(h) == "WorkerW") worker = h;
            var a = Tocador(); var b = Tocador();
            var w = JanelaDoVideo(a, b);
            w.Show();
            var hw = new WindowInteropHelper(w).Handle;
            VirarFilha(hw, worker != IntPtr.Zero ? worker : pai);
            var item = new Tela1 { Monitor = t.H, Area = t.Area, Janela = w, Hwnd = hw, Pai = worker, A = a, B = b, Ativo = a };
            Iniciar(item);
            return item;
        }

        Tela1 CriarGdi(Tela t)
        {
            var f = new System.Windows.Forms.Form
            {
                FormBorderStyle = System.Windows.Forms.FormBorderStyle.None, ShowInTaskbar = false,
                StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new System.Drawing.Point(-32000, -32000),
                BackColor = System.Drawing.Color.FromArgb(200, 0, 120),
            };
            f.Show();
            Anexar(f.Handle);
            var item = new Tela1 { Monitor = t.H, Area = t.Area, Forma = f, Hwnd = f.Handle, A = new MediaElement(), B = new MediaElement() };
            item.Ativo = item.A;
            Posicionar(item);
            return item;
        }

        Tela1 CriarDireto(Tela t, bool software, bool transparente = false)
        {
            var a = Tocador();
            var b = Tocador();
            b.Opacity = 0;
            var grade = new Grid { Background = Brushes.Black };
            grade.Children.Add(b);
            grade.Children.Add(a);
            var w = new Window
            {
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false,
                Background = Brushes.Black, Content = grade, Title = "MacShell Papel Animado",
                Left = -32000, Top = -32000, Width = 16, Height = 16, AllowsTransparency = transparente,
            };
            w.Show();
            var hwnd = new WindowInteropHelper(w).Handle;
            if (software) HwndSource.FromHwnd(hwnd).CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
            if (layoutNovo && !transparente) HwndSource.FromHwnd(hwnd).AddHook(ManterCamadas);
            Anexar(hwnd, transparente);
            var item = new Tela1 { Monitor = t.H, Area = t.Area, Janela = w, A = a, B = b, Ativo = a, Hwnd = hwnd };
            a.MediaEnded += (s, e) => Trocar(item);
            b.MediaEnded += (s, e) => Trocar(item);
            Posicionar(item);
            a.Play();
            b.Play(); b.Pause(); b.Position = TimeSpan.Zero;
            return item;
        }

        Tela1 CriarFilha(Tela t, bool software)
        {
            var a = Tocador();
            var b = Tocador();
            b.Opacity = 0;
            var grade = new Grid { Background = Brushes.Black };
            grade.Children.Add(b);
            grade.Children.Add(a);

            long exHost = WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | (layoutNovo ? WS_EX_LAYERED : 0);
            var host = new HwndSource(new HwndSourceParameters("MacShell Papel Animado")
            {
                WindowStyle = unchecked((int)WS_POPUP), ExtendedWindowStyle = (int)exHost,
                PositionX = -32000, PositionY = -32000, Width = 16, Height = 16,
            });
            IntPtr hh = host.Handle;
            if (layoutNovo) SetLayeredWindowAttributes(hh, 0, 255, 2);    // opacidade total, antes de virar filha
            SetParent(hh, pai);
            long estilo = (long)GetLong(hh, GWL_STYLE);
            SetLong(hh, GWL_STYLE, (IntPtr)((estilo & ~(WS_POPUP | WS_CAPTION | WS_THICKFRAME)) | WS_CHILD | WS_VISIBLE | WS_DISABLED));

            int w = t.Area.right - t.Area.left, h = t.Area.bottom - t.Area.top;
            var conteudo = new HwndSource(new HwndSourceParameters("MacShell Papel Animado Video")
            {
                WindowStyle = unchecked((int)(WS_CHILD | WS_VISIBLE | WS_DISABLED)), ParentWindow = hh,
                PositionX = 0, PositionY = 0, Width = w, Height = h,
            });
            conteudo.CompositionTarget.BackgroundColor = Colors.Black;
            if (software) conteudo.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
            conteudo.RootVisual = grade;

            var item = new Tela1 { Monitor = t.H, Area = t.Area, Host = host, Conteudo = conteudo, A = a, B = b, Ativo = a, Hwnd = hh };
            a.MediaEnded += (s, e) => Trocar(item);
            b.MediaEnded += (s, e) => Trocar(item);
            Posicionar(item);
            a.Play();
            b.Play(); b.Pause(); b.Position = TimeSpan.Zero;      // pronto no primeiro quadro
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

        // O último quadro do vídeo emenda no primeiro: o outro tocador, já no quadro 0, continua dali
        void Trocar(Tela1 t)
        {
            var velho = t.Ativo;
            var novo = velho == t.A ? t.B : t.A;
            novo.Opacity = 1;
            Panel.SetZIndex(novo, 1);
            if (!t.Pausado) novo.Play();
            velho.Opacity = 0;
            Panel.SetZIndex(velho, 0);
            velho.Pause();
            velho.Position = TimeSpan.Zero;
            t.Ativo = novo;
        }

        // A área do monitor, em coordenadas da janela-mãe (que começa no canto da área virtual)
        void Posicionar(Tela1 t)
        {
            var r = t.Area;
            IntPtr dono = t.Pai != IntPtr.Zero ? t.Pai : pai;
            MapWindowPoints(IntPtr.Zero, dono, ref r, 2);
            // 24H2+: logo abaixo da camada dos ícones; clássico: no topo do WorkerW
            IntPtr depois = t.Pai == IntPtr.Zero && layoutNovo && defView != IntPtr.Zero ? defView : IntPtr.Zero;
            if (t.Interna != IntPtr.Zero)
                Native.SetWindowPos(t.Interna, IntPtr.Zero, 0, 0, r.right - r.left, r.bottom - r.top, SWP_NOACTIVATE | SWP_SHOWWINDOW | 0x0004);
            Native.SetWindowPos(t.Hwnd, depois, r.left, r.top, r.right - r.left, r.bottom - r.top, SWP_NOACTIVATE | SWP_SHOWWINDOW);
            if (t.Conteudo != null)
                Native.SetWindowPos(t.Conteudo.Handle, IntPtr.Zero, 0, 0, r.right - r.left, r.bottom - r.top, SWP_NOACTIVATE | SWP_SHOWWINDOW | 0x0004);
        }

        static IntPtr AcharPai(out IntPtr defView, out bool novo)
        {
            defView = IntPtr.Zero;
            novo = false;
            IntPtr progman = Native.FindWindow("Progman", null);
            if (progman == IntPtr.Zero) return IntPtr.Zero;
            IntPtr r;
            SendMessageTimeout(progman, 0x052C, (IntPtr)0xD, (IntPtr)1, 0, 1000, out r);
            if (Native.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null) == IntPtr.Zero && !ExisteWorkerComIcones())
                SendMessageTimeout(progman, 0x052C, IntPtr.Zero, IntPtr.Zero, 0, 1000, out r);   // jeito antigo
            IntPtr dv = Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            bool elevada = ((long)GetLong(progman, GWL_EXSTYLE) & WS_EX_NOREDIRECTIONBITMAP) != 0;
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
                                  " visível=" + Native.IsWindowVisible(t.Hwnd) + " filha de " + Classe(GetParentW(t.Hwnd)) +
                                  " conteúdo=" + (t.Conteudo != null && Native.IsWindowVisible(t.Conteudo.Handle) ? "visível" : "oculto") + " vídeo=" + (t.A.HasVideo ? t.A.NaturalVideoWidth + "x" + t.A.NaturalVideoHeight : "não carregou"));
                }
                Programa.Log(linhas.ToString());
            }
            catch (Exception ex) { Programa.Log("Papel animado, diagnóstico: " + ex.Message); }
        }

        [DllImport("user32.dll", EntryPoint = "GetParent")] static extern IntPtr GetParentW(IntPtr h);

        /// <summary>
        /// A cada segundo, pelo MacShell. Reconstrói se o Explorador reiniciou ou os monitores mudaram,
        /// e pausa ou volta a tocar cada tela.
        /// </summary>
        public void Atualizar(IntPtr monitorTelaCheia)
        {
            if (DateTime.Now - ultimaVerificacao < TimeSpan.FromSeconds(2)) return;
            ultimaVerificacao = DateTime.Now;
            if (telas.Count == 0 || !Native.IsWindow(pai) || telas.Any(t => !Native.IsWindow(t.Hwnd)) || Assinatura(Tela.Listar()) != assinatura)
            {
                if (File.Exists(video)) Montar();
                return;
            }
            string motivoGeral = MotivoParaPausar();
            IntPtr frente = Native.GetForegroundWindow();
            IntPtr monitorMaximizado = frente != IntPtr.Zero && Native.IsZoomed(frente) ? Native.MonitorFromWindow(frente, 2) : IntPtr.Zero;
            foreach (var t in telas)
            {
                bool pausar = motivoGeral != null || t.Monitor == monitorTelaCheia || t.Monitor == monitorMaximizado;
                if (pausar == t.Pausado) continue;
                t.Pausado = pausar;
                if (pausar) t.Ativo.Pause(); else t.Ativo.Play();
            }
        }

        // Pausa em todas as telas: na bateria (se escolhido), no perfil Economia ou com teste do PerfilCerto
        string MotivoParaPausar()
        {
            Native.SYSTEM_POWER_STATUS ps;
            if (pausarNaBateria && Native.GetSystemPowerStatus(out ps) && ps.ACLineStatus == 0) return "bateria";
            var pc = CanalPerfilCerto.Atual;
            if (pc != null && pc.Perfil == "economia") return "economia";
            if (pc != null && pc.Ocupado) return "teste";
            return null;
        }

        public void Parar() => Desmontar(true);

        void Desmontar(bool redesenhar)
        {
            foreach (var t in telas)
            {
                try { t.A.Close(); } catch { }
                try { t.B.Close(); } catch { }
                try { if (t.Conteudo != null) t.Conteudo.Dispose(); } catch { }
                try { if (t.Host != null) t.Host.Dispose(); } catch { }
                try { if (t.Janela != null) t.Janela.Close(); } catch { }
                try { if (t.Forma != null) t.Forma.Close(); } catch { }
            }
            bool havia = telas.Count > 0;
            telas.Clear();
            if (redesenhar && havia)
            {
                // O Windows volta a desenhar o papel de parede de sempre
                var atual = new StringBuilder(520);
                if (SpiTexto(0x73, (uint)atual.Capacity, atual, 0)) SpiDefinir(20, 0, atual.ToString(), 0);
            }
        }
    }
}
