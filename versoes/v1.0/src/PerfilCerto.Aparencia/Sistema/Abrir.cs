using System;
using System.Diagnostics;
using System.IO;

namespace MacShell
{
    static class Abrir
    {
        public static void Executar(string caminho)
        {
            try
            {
                caminho = AppDaLoja.Atual(caminho);   // o app pode ter sido atualizado com a barra aberta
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
