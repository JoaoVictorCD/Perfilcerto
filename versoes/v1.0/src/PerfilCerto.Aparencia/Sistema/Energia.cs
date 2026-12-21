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
    static class Energia
    {
        [DllImport("powrprof.dll")] static extern bool SetSuspendState(bool hibernar, bool forcar, bool semDespertar);
        [DllImport("user32.dll")] static extern bool LockWorkStation();

        static void Comando(string args)
        {
            try
            {
                var psi = new ProcessStartInfo("shutdown.exe", args) { UseShellExecute = false, CreateNoWindow = true };
                Process.Start(psi);
            }
            catch (Exception ex) { Programa.Log("Energia: " + ex.Message); }
        }

        public static void Suspender()
        {
            // Espera o menu fechar antes de suspender
            var t = new Thread(() => { Thread.Sleep(400); SetSuspendState(false, false, false); });
            t.IsBackground = true;
            t.Start();
        }

        public static void Reiniciar() { Comando("/r /t 0"); }
        public static void Desligar() { Comando("/s /hybrid /t 0"); }
        public static void Sair() { Comando("/l"); }
        public static void Bloquear() { LockWorkStation(); }
    }
}
