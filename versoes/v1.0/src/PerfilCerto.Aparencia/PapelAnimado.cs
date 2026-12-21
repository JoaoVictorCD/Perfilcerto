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

        const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
        const long WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_POPUP = 0x80000000, WS_CAPTION = 0x00C00000, WS_THICKFRAME = 0x00040000,
                   WS_DISABLED = 0x08000000, WS_EX_TRANSPARENT = 0x20, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000;
        const uint SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;

        // Dois tocadores por tela: enquanto um toca, o outro espera parado no primeiro quadro. No fim, o
        // que esperava assume na hora (sem a pausa que o Windows faz ao voltar o vídeo para o começo).
        class Tela1 { public IntPtr Monitor; public Native.RECT Area; public Window Janela; public MediaElement A, B, Ativo; public IntPtr Hwnd; public bool Pausado; }

        readonly string video;
        readonly bool pausarNaBateria;
        readonly List<Tela1> telas = new List<Tela1>();
        IntPtr pai, defView;
        bool layoutNovo;
        string assinatura = "";
        DateTime ultimaVerificacao = DateTime.MinValue;

        public PapelAnimado(string video, bool pausarNaBateria)
        {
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
            Programa.Log("Papel animado: " + Path.GetFileName(video) + " em " + telas.Count + " tela(s), " + (layoutNovo ? "24H2+" : "clássico"));
        }

        static string Assinatura(List<Tela> lista) =>
            string.Join(";", lista.Select(t => t.Area.left + "," + t.Area.top + "," + t.Area.right + "," + t.Area.bottom));

        Tela1 Criar(Tela t)
        {
            var a = Tocador();
            var b = Tocador();
            b.Opacity = 0;
            var grade = new Grid();
            grade.Children.Add(b);
            grade.Children.Add(a);
            var w = new Window
            {
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false,
                Background = Brushes.Black, Content = grade, Title = "MacShell Papel Animado",
                Left = -32000, Top = -32000, Width = 10, Height = 10,
            };
            w.Show();                                   // fora da tela; depois vira filha da área de trabalho
            var hwnd = new WindowInteropHelper(w).Handle;
            long estilo = (long)GetLong(hwnd, GWL_STYLE);
            estilo = (estilo & ~(WS_POPUP | WS_CAPTION | WS_THICKFRAME)) | WS_CHILD | WS_DISABLED;
            SetLong(hwnd, GWL_STYLE, (IntPtr)estilo);
            long ex = (long)GetLong(hwnd, GWL_EXSTYLE);
            SetLong(hwnd, GWL_EXSTYLE, (IntPtr)((ex & ~WS_EX_APPWINDOW) | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW));
            SetParent(hwnd, pai);
            var item = new Tela1 { Monitor = t.H, Area = t.Area, Janela = w, A = a, B = b, Ativo = a, Hwnd = hwnd };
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
            MapWindowPoints(IntPtr.Zero, pai, ref r, 2);
            // 24H2+: logo abaixo da camada dos ícones; clássico: no topo do WorkerW
            IntPtr depois = layoutNovo && defView != IntPtr.Zero ? defView : IntPtr.Zero;
            Native.SetWindowPos(t.Hwnd, depois, r.left, r.top, r.right - r.left, r.bottom - r.top, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }

        static IntPtr AcharPai(out IntPtr defView, out bool novo)
        {
            defView = IntPtr.Zero;
            novo = false;
            IntPtr progman = Native.FindWindow("Progman", null);
            if (progman == IntPtr.Zero) return IntPtr.Zero;
            IntPtr r;
            SendMessageTimeout(progman, 0x052C, (IntPtr)0xD, (IntPtr)1, 0, 1000, out r);
            SendMessageTimeout(progman, 0x052C, IntPtr.Zero, IntPtr.Zero, 0, 1000, out r);
            IntPtr dv = Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (dv != IntPtr.Zero && Native.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null) != IntPtr.Zero)
            {
                defView = dv;
                novo = true;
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
                try { t.Janela.Close(); } catch { }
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
