using System;
using System.IO;

namespace MacShell
{
    // Esconder, reesconder e devolver a barra de tarefas do Windows
    partial class ShellMac
    {
        // ---- barra de tarefas do Windows
        void EsconderBarraWindows()
        {
            IntPtr tb = Native.FindWindow("Shell_TrayWnd", null);
            if (tb == IntPtr.Zero) return;
            var d = AppBar.Novo(tb);
            int atual = (int)Native.SHAppBarMessage(4, ref d).ToInt64(); // ABM_GETSTATE
            if (estadoBarraOriginal < 0)
            {
                // O estado original fica salvo em arquivo para sobreviver a um fechamento forcado
                if (File.Exists(ArquivoEstado))
                {
                    int salvo;
                    estadoBarraOriginal = int.TryParse(File.ReadAllText(ArquivoEstado).Trim(), out salvo) ? salvo : 0;
                }
                else
                {
                    estadoBarraOriginal = atual;
                    try { File.WriteAllText(ArquivoEstado, atual.ToString()); } catch { }
                }
            }
            d.lParam = (IntPtr)(atual | 1); // ABS_AUTOHIDE
            Native.SHAppBarMessage(10, ref d); // ABM_SETSTATE
            Native.ShowWindow(tb, 0);
            IntPtr s = IntPtr.Zero;
            while ((s = Native.FindWindowEx(IntPtr.Zero, s, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
                Native.ShowWindow(s, 0);
            barraWinEscondida = true;
            VigiarBarraWindows();   // o Explorador pode ter reiniciado: o processo dele muda
        }

        void ReesconderBarraWindows()
        {
            // O vigia mostrou a barra do Windows enquanto o MacShell estava travado: esconde direito de novo
            if (File.Exists(Vigia.ArquivoDevolvida))
            {
                try { File.Delete(Vigia.ArquivoDevolvida); } catch { }
                EsconderBarraWindows();
                return;
            }
            IntPtr tb = Native.FindWindow("Shell_TrayWnd", null);
            if (tb != IntPtr.Zero && Native.IsWindowVisible(tb)) Native.ShowWindow(tb, 0);
            IntPtr s = IntPtr.Zero;
            while ((s = Native.FindWindowEx(IntPtr.Zero, s, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
                if (Native.IsWindowVisible(s)) Native.ShowWindow(s, 0);
        }

        void RestaurarBarraWindows(bool final)
        {
            PararDeVigiarBarraWindows();
            IntPtr tb = Native.FindWindow("Shell_TrayWnd", null);
            barraWinEscondida = false;
            if (tb == IntPtr.Zero) return;
            var d = AppBar.Novo(tb);
            d.lParam = (IntPtr)Math.Max(0, estadoBarraOriginal);   // do jeito que voce tinha deixado
            Native.SHAppBarMessage(10, ref d);
            Native.ShowWindow(tb, 5);
            IntPtr s = IntPtr.Zero;
            while ((s = Native.FindWindowEx(IntPtr.Zero, s, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
                Native.ShowWindow(s, 5);
            if (final) { try { File.Delete(ArquivoEstado); } catch { } }
        }

        // Ao minimizar um programa, o Windows mostra a própria barra (é para onde a janela "voa"), e o
        // foco vai para ela. Antes, só o timer de 1 s a escondia de novo: ela ficava piscando na tela.
        // Agora o MacShell ouve o Windows e esconde na hora: quando a barra do Explorador aparece
        // (EVENT_OBJECT_SHOW, só do processo do Explorador) e quando uma janela minimiza.
        Native.WinEventProc procBarraWindows;
        IntPtr ganchoMostrar, ganchoMinimizar;

        void VigiarBarraWindows()
        {
            PararDeVigiarBarraWindows();
            IntPtr tb = Native.FindWindow("Shell_TrayWnd", null);
            if (tb == IntPtr.Zero) return;
            uint pidExplorador;
            Native.GetWindowThreadProcessId(tb, out pidExplorador);
            if (procBarraWindows == null) procBarraWindows = new Native.WinEventProc(AoEventoBarraWindows);
            ganchoMostrar = Native.SetWinEventHook(0x8002, 0x8002, IntPtr.Zero, procBarraWindows, pidExplorador, 0, 0);   // EVENT_OBJECT_SHOW
            ganchoMinimizar = Native.SetWinEventHook(0x16, 0x17, IntPtr.Zero, procBarraWindows, 0, 0, 0);   // EVENT_SYSTEM_MINIMIZESTART/END
        }

        void PararDeVigiarBarraWindows()
        {
            if (ganchoMostrar != IntPtr.Zero) { Native.UnhookWinEvent(ganchoMostrar); ganchoMostrar = IntPtr.Zero; }
            if (ganchoMinimizar != IntPtr.Zero) { Native.UnhookWinEvent(ganchoMinimizar); ganchoMinimizar = IntPtr.Zero; }
        }

        void AoEventoBarraWindows(IntPtr gancho, uint evento, IntPtr hwnd, int obj, int filho, uint thread, uint tempo)
        {
            try
            {
                if (!barraWinEscondida) return;
                if (evento == 0x8002)
                {
                    if (obj != 0) return;   // OBJID_WINDOW: a janela em si, não um item dentro dela
                    string classe = Native.Classe(hwnd);
                    if (classe == "Shell_TrayWnd" || classe == "Shell_SecondaryTrayWnd") Native.ShowWindow(hwnd, 0);
                }
                else ReesconderBarraWindows();
            }
            catch (Exception ex) { Programa.Log("Barra do Windows: " + ex.Message); }
        }

        public void AlternarBarraWindows()
        {
            if (barraWinEscondida) RestaurarBarraWindows(false);
            else EsconderBarraWindows();
            // No modo sobreposto a barra do Windows aparece no mesmo lugar da nossa
            if (modoSobreposto)
                foreach (var b in barras) if (b.Sobreposta) b.Visivel(barraWinEscondida && b.Monitor != monitorCheio);
        }

        public void AoReiniciarExplorer()
        {
            if (cfg.EsconderBarraWindows || barraWinEscondida) EsconderBarraWindows();
            foreach (var b in barras) if (b.Barra != null) b.Barra.Registrar();
            foreach (var d in docks) d.Reservar();
        }
    }
}
