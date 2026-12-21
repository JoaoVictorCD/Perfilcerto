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
