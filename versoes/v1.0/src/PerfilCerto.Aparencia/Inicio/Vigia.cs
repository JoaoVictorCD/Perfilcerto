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
    // Um segundo processo, bem leve, que so observa o MacShell. Se o MacShell fechar sem arrumar
    // (travou, foi encerrado a forca) ou ficar sem responder, ele mostra a barra de tarefas do Windows
    // de volta, para voce nunca ficar sem barra nenhuma.
    static class Vigia
    {
        [DllImport("user32.dll")] static extern bool IsHungAppWindow(IntPtr h);

        static EventWaitHandle saidaLimpa;

        // Aviso para o MacShell (quando voltar a responder) de que a barra do Windows foi mostrada
        public static string ArquivoDevolvida { get { return Path.Combine(Programa.Pasta, "barra_devolvida.txt"); } }

        // Chamado pelo MacShell depois de abrir as janelas
        public static void Iniciar(IntPtr janela)
        {
            try
            {
                int pid = Process.GetCurrentProcess().Id;
                saidaLimpa = new EventWaitHandle(false, EventResetMode.ManualReset, "MacShell_SaidaLimpa_" + pid);
                Process.Start(new ProcessStartInfo(Programa.Exe, Programa.Modo + " --vigia " + pid + " " + janela.ToInt64()) { UseShellExecute = false });
            }
            catch (Exception ex) { Programa.Log("Vigia: " + ex.Message); }
        }

        // O MacShell avisa que fechou direito (e ja devolveu a barra ele mesmo)
        public static void MarcarSaidaLimpa()
        {
            try { if (saidaLimpa != null) saidaLimpa.Set(); } catch { }
        }

        public static void Rodar(string textoPid, string textoJanela)
        {
            int pid;
            long jan;
            if (!int.TryParse(textoPid, out pid) || !long.TryParse(textoJanela, out jan)) return;
            Process macshell;
            EventWaitHandle limpa;
            try
            {
                macshell = Process.GetProcessById(pid);
                limpa = EventWaitHandle.OpenExisting("MacShell_SaidaLimpa_" + pid);
            }
            catch { return; }
            try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.Idle; } catch { }

            var janela = (IntPtr)jan;
            int semResposta = 0;
            bool devolvida = false;
            while (!macshell.WaitForExit(2000))
            {
                // O Windows considera "sem responder" depois de 5 s; esperamos mais uns 8 s
                if (IsHungAppWindow(janela))
                {
                    if (++semResposta >= 4 && !devolvida)
                    {
                        Programa.Log("Vigia: o MacShell parou de responder; mostrando a barra do Windows");
                        DevolverBarra(false);
                        devolvida = true;
                    }
                }
                else { semResposta = 0; devolvida = false; }   // voltou: o proprio MacShell esconde a barra de novo
            }
            if (limpa.WaitOne(0)) return;
            Programa.Log("Vigia: o MacShell fechou sem arrumar; devolvendo a barra do Windows");
            DevolverBarra(true);
        }

        static void DevolverBarra(bool apagarEstado)
        {
            string arq = Path.Combine(Programa.Pasta, "estado_barra.txt");
            int estado = 0;
            try { if (File.Exists(arq)) int.TryParse(File.ReadAllText(arq).Trim(), out estado); } catch { }
            IntPtr tb = Native.FindWindow("Shell_TrayWnd", null);
            if (tb != IntPtr.Zero)
            {
                var d = AppBar.Novo(tb);
                d.lParam = (IntPtr)Math.Max(0, estado);
                Native.SHAppBarMessage(10, ref d); // ABM_SETSTATE
                Native.ShowWindow(tb, 5);
            }
            IntPtr s = IntPtr.Zero;
            while ((s = Native.FindWindowEx(IntPtr.Zero, s, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
                Native.ShowWindow(s, 5);
            if (apagarEstado) { try { File.Delete(arq); } catch { } }
            else { try { File.WriteAllText(ArquivoDevolvida, "1"); } catch { } }
        }
    }
}
