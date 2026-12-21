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
    static class Abrir
    {
        public static void Executar(string caminho)
        {
            try
            {
                if (caminho.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                {
                    Process.Start("explorer.exe", "\"" + caminho + "\"");
                    return;
                }
                var psi = new ProcessStartInfo(caminho);
                psi.UseShellExecute = true;
                try { if (File.Exists(caminho)) psi.WorkingDirectory = Path.GetDirectoryName(caminho); } catch { }
                Process.Start(psi);
            }
            catch (Exception ex) { Programa.Log("Abrir " + caminho + ": " + ex.Message); }
        }

        public static void Url(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { Programa.Log("Url: " + ex.Message); }
        }

        public static void Notepad(string arquivo)
        {
            try { Process.Start("notepad.exe", "\"" + arquivo + "\""); } catch { }
        }

    }
}
