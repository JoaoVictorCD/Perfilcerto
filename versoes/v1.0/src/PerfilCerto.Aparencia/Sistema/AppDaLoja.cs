using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Windows.Management.Deployment;

namespace MacShell
{
    // Apps da Loja (Claude, por exemplo) ficam em ...\WindowsApps\Nome_versão_arquitetura_recurso_editor\.
    // A pasta muda a cada atualização do app: um atalho com o caminho completo para de abrir.
    static class AppDaLoja
    {
        const string Pasta = "\\WindowsApps\\";

        // Família do pacote (Nome_editor) e o caminho dentro dele. false = não é app da Loja
        internal static bool Separar(string caminho, out string familia, out string dentro)
        {
            familia = dentro = null;
            int i = caminho == null ? -1 : caminho.IndexOf(Pasta, StringComparison.OrdinalIgnoreCase);
            if (i < 0) return false;
            string resto = caminho.Substring(i + Pasta.Length);
            int barra = resto.IndexOf('\\');
            if (barra <= 0) return false;
            var partes = resto.Substring(0, barra).Split('_');
            if (partes.Length != 5) return false;
            familia = partes[0] + "_" + partes[4];
            dentro = resto.Substring(barra + 1);
            return true;
        }

        // O mesmo programa, mesmo em versões diferentes
        public static bool Mesmo(string a, string b)
        {
            string fa, da, fb, db;
            return Separar(a, out fa, out da) && Separar(b, out fb, out db)
                && fa.Equals(fb, StringComparison.OrdinalIgnoreCase) && da.Equals(db, StringComparison.OrdinalIgnoreCase);
        }

        // O caminho na versão instalada agora. Sem achar, devolve o mesmo
        public static string Atual(string caminho)
        {
            string familia, dentro;
            if (!Separar(caminho, out familia, out dentro) || File.Exists(caminho)) return caminho;
            try
            {
                // "" = o usuário atual, sem precisar de administrador
                return new PackageManager().FindPackagesForUser("", familia)
                           .OrderByDescending(p => caminho.Contains("_" + p.Id.FullName.Split('_')[2] + "_"))   // mesma arquitetura
                           .ThenByDescending(p => p.InstalledDate)
                           .Select(p => Path.Combine(p.InstalledLocation.Path, dentro))
                           .FirstOrDefault(File.Exists) ?? caminho;
            }
            catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException)
            {
                Programa.Log("App da Loja " + familia + ": " + ex.Message);
                return caminho;
            }
        }
    }
}
