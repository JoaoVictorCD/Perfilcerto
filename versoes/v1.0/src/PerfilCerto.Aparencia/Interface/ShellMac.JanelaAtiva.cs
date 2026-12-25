using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace MacShell
{
    // Janela ativa, maximizada e tela cheia (eventos do Windows)
    partial class ShellMac
    {
        // ---- janela ativa e tela cheia
        void AoMudarJanela(IntPtr gancho, uint evento, IntPtr hwnd, int obj, int filho, uint thread, uint tempo)
        {
            try
            {
                SeguirJanelaDaFrente(hwnd);
                AtualizarAppAtivo(hwnd);
                VerificarTelaCheia();
                VerificarMaximizado();
                AtualizarDocks();
            }
            catch (Exception ex) { Programa.Log("Evento: " + ex.Message); }
        }

        void AtualizarAppAtivo(IntPtr h)
        {
            if (h == IntPtr.Zero) return;
            uint pid;
            Native.GetWindowThreadProcessId(h, out pid);
            if (pid == meuPid) return;
            string classe = Native.Classe(h);
            if (classe == "Progman" || classe == "WorkerW")
            {
                JanelaAtiva = IntPtr.Zero;
                foreach (var b in barras) b.DefinirApp("Área de Trabalho");
                return;
            }
            if (classe == "Shell_TrayWnd" || classe == "Shell_SecondaryTrayWnd" ||
                classe == "Windows.UI.Core.CoreWindow" || classe == "XamlExplorerHostIslandWindow" ||
                classe == "TopLevelWindowForOverflowXamlIsland" || classe == "NotifyIconOverflowWindow")
                return;
            JanelaAtiva = h;
            string nomeApp = NomeApp(h, pid);
            foreach (var b in barras) b.DefinirApp(nomeApp);
        }

        string NomeApp(IntPtr h, uint pid)
        {
            string caminho = Native.CaminhoProcesso(pid);
            if (caminho == null) return Native.Titulo(h);
            string arq = Path.GetFileName(caminho);
            if (arq.Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
            {
                string t = Native.Titulo(h);
                return t.Length > 0 ? t : "App";
            }
            return Janelas.NomeDoExe(caminho);
        }

        Native.WinEventProc procPosicao;
        IntPtr ganchoPosicao;
        uint threadSeguida;

        // Os docks e o papel animado, que fecha com um jogo aberto, usam a mesma lista de janelas
        void AtualizarDocks()
        {
            var janelas = Janelas.Listar(meuPid);
            if (papelAnimado != null) papelAnimado.DefinirJogo(jogos.Aberto(janelas));
            foreach (var d in docks) if (d.Monitor != monitorCheio) d.AtualizarIndicadores(janelas);
        }

        // Avisos de "a janela mudou de lugar ou de tamanho" so do programa da frente.
        // Ouvir o sistema inteiro faria o MacShell acordar a cada movimento do mouse.
        void SeguirJanelaDaFrente(IntPtr h)
        {
            if (procPosicao == null || h == IntPtr.Zero) return;
            uint pid;
            uint tid = Native.GetWindowThreadProcessId(h, out pid);
            if (tid == 0 || pid == meuPid || tid == threadSeguida) return;
            if (ganchoPosicao != IntPtr.Zero) Native.UnhookWinEvent(ganchoPosicao);
            ganchoPosicao = Native.SetWinEventHook(0x800B, 0x800B, IntPtr.Zero, procPosicao, pid, tid, 0); // EVENT_OBJECT_LOCATIONCHANGE
            threadSeguida = ganchoPosicao != IntPtr.Zero ? tid : 0;
        }

        // A janela da frente esta maximizada no monitor principal?
        void VerificarMaximizado()
        {
            if (docks.Count == 0 || !(cfg.EncolherDockMaximizado || cfg.EsconderDockMaximizado)) return;
            IntPtr h = Native.GetForegroundWindow();
            if (h == IntPtr.Zero) return;
            uint pid;
            Native.GetWindowThreadProcessId(h, out pid);
            if (pid == meuPid) return; // menus e janelas do MacShell nao mudam o estado
            string c = Native.Classe(h);
            bool programa = c != "Progman" && c != "WorkerW" && c != "Shell_TrayWnd";
            bool max = programa && Native.IsZoomed(h);
            // O dock que se esconde não reserva espaço: a janela encaixada também passa por baixo dele
            Native.RECT r = default(Native.RECT);
            bool encaixada = programa && cfg.EsconderDockMaximizado && Native.IsWindowArranged(h) && Native.GetWindowRect(h, out r);
            // Muda so o dock do monitor onde esta a janela da frente
            IntPtr mon = Native.MonitorFromWindow(h, 2);
            foreach (var d in docks) if (d.Monitor == mon) d.Compactar(max || (encaixada && d.CobertoPor(r)));
        }

        // Maximizar dispara dezenas de avisos de posição durante a animação do Windows. Mexer no dock
        // ali no meio (ele libera o espaço de baixo, e o Windows redimensiona a janela de novo) dava
        // uma travadinha na animação. Agora espera a janela parar de mexer (250 ms) e muda uma vez só.
        DispatcherTimer esperaPosicao;

        void AoMudarPosicao(IntPtr gancho, uint evento, IntPtr hwnd, int obj, int filho, uint thread, uint tempo)
        {
            // So interessa a janela da frente (maximizar e restaurar mudam a posicao dela)
            if (obj != 0 || hwnd != Native.GetForegroundWindow()) return;
            if (esperaPosicao == null)
            {
                esperaPosicao = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
                esperaPosicao.Tick += (s, e) =>
                {
                    esperaPosicao.Stop();
                    try { VerificarMaximizado(); } catch (Exception ex) { Programa.Log("Maximizado: " + ex.Message); }
                };
            }
            esperaPosicao.Stop();
            esperaPosicao.Start();
        }

        void VerificarTelaCheia()
        {
            IntPtr h = Native.GetForegroundWindow();
            bool cheia = false;
            IntPtr monCheio = IntPtr.Zero;
            if (h != IntPtr.Zero)
            {
                uint pid;
                Native.GetWindowThreadProcessId(h, out pid);
                if (pid == meuPid) return; // nossas janelas nao mudam o estado
                string c = Native.Classe(h);
                if (c != "Progman" && c != "WorkerW" && c != "Shell_TrayWnd")
                {
                    Native.RECT r;
                    if (Native.GetWindowRect(h, out r))
                    {
                        IntPtr mon = Native.MonitorFromWindow(h, 2);
                        var mi = new Native.MONITORINFO();
                        mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO));
                        if (Native.GetMonitorInfo(mon, ref mi))
                        {
                            cheia = r.left <= mi.rcMonitor.left && r.top <= mi.rcMonitor.top &&
                                    r.right >= mi.rcMonitor.right && r.bottom >= mi.rcMonitor.bottom;
                            if (cheia) monCheio = mon;
                        }
                    }
                }
            }
            // Esconde a barra e o dock so do monitor onde o jogo ou video esta em tela cheia
            if (monCheio != monitorCheio)
            {
                monitorCheio = monCheio;
                emTelaCheia = cheia;
                foreach (var b in barras) b.Visivel(b.Monitor != monCheio && (!b.Sobreposta || barraWinEscondida));
                foreach (var d in docks) d.Visivel(d.Monitor != monCheio);
                if (widgets != null) widgets.Visivel(!cheia);
            }
        }
    }
}
