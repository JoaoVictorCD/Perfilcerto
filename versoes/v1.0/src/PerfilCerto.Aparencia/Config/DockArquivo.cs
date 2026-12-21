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
    class ItemDock
    {
        public string Nome;
        public string Caminho;
        public bool Separador;
    }

    static class DockArquivo
    {
        public static string Arquivo { get { return Path.Combine(Programa.Pasta, "dock.txt"); } }

        public static List<ItemDock> Carregar()
        {
            if (!File.Exists(Arquivo)) CriarPadrao();
            var lista = new List<ItemDock>();
            try
            {
                foreach (var linha in File.ReadAllLines(Arquivo))
                {
                    var l = linha.Trim();
                    if (l.Length == 0 || l.StartsWith("#")) continue;
                    if (l == "---") { lista.Add(new ItemDock { Separador = true }); continue; }
                    int i = l.IndexOf('|');
                    if (i <= 0) continue;
                    lista.Add(new ItemDock { Nome = l.Substring(0, i).Trim(), Caminho = l.Substring(i + 1).Trim() });
                }
            }
            catch (Exception ex) { Programa.Log("Dock: " + ex.Message); }
            return lista;
        }

        static void CriarPadrao()
        {
            var linhas = new List<string>();
            linhas.Add("# Apps do dock, um por linha, no formato: Nome|Caminho");
            linhas.Add("# Dica: abra a busca (Alt+Espaco), clique com o botao direito num app > Adicionar ao Dock");
            linhas.Add("# Uma linha com --- vira um separador");
            var nomes = new HashSet<string>();
            Action<string, string> add = (n, p) =>
            {
                if (nomes.Contains(n)) return;
                if (p.StartsWith("shell:") || File.Exists(p)) { linhas.Add(n + "|" + p); nomes.Add(n); }
            };
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

            add("Explorador de Arquivos", Path.Combine(win, "explorer.exe"));
            add("Microsoft Edge", Path.Combine(pf86, @"Microsoft\Edge\Application\msedge.exe"));
            add("Google Chrome", Path.Combine(pf, @"Google\Chrome\Application\chrome.exe"));
            add("Google Chrome", Path.Combine(local, @"Google\Chrome\Application\chrome.exe"));
            add("Firefox", Path.Combine(pf, @"Mozilla Firefox\firefox.exe"));
            add("Steam", Path.Combine(pf86, @"Steam\steam.exe"));
            add("Visual Studio Code", Path.Combine(local, @"Programs\Microsoft VS Code\Code.exe"));
            add("Spotify", Path.Combine(roaming, @"Spotify\Spotify.exe"));
            add("Bloco de Notas", @"shell:AppsFolder\Microsoft.WindowsNotepad_8wekyb3d8bbwe!App");
            add("Calculadora", @"shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App");
            add("Configurações", @"shell:AppsFolder\windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel");
            linhas.Add("---");
            linhas.Add("Lixeira|shell:RecycleBinFolder");
            try { File.WriteAllLines(Arquivo, linhas, new UTF8Encoding(true)); }
            catch (Exception ex) { Programa.Log("Dock padrao: " + ex.Message); }
        }

        public static void Adicionar(string nome, string caminho)
        {
            try
            {
                var linhas = File.Exists(Arquivo) ? File.ReadAllLines(Arquivo).ToList() : new List<string>();
                string nova = nome.Replace("|", " ") + "|" + caminho;
                int sep = linhas.FindLastIndex(x => x.Trim() == "---");
                if (sep >= 0) linhas.Insert(sep, nova); else linhas.Add(nova);
                File.WriteAllLines(Arquivo, linhas, new UTF8Encoding(true));
            }
            catch (Exception ex) { Programa.Log("Adicionar: " + ex.Message); }
        }

        public static void Remover(string caminho)
        {
            try
            {
                var linhas = File.ReadAllLines(Arquivo).ToList();
                int idx = linhas.FindIndex(x =>
                {
                    int i = x.IndexOf('|');
                    return i > 0 && !x.TrimStart().StartsWith("#") &&
                           string.Equals(x.Substring(i + 1).Trim(), caminho, StringComparison.OrdinalIgnoreCase);
                });
                if (idx >= 0) linhas.RemoveAt(idx);
                File.WriteAllLines(Arquivo, linhas, new UTF8Encoding(true));
            }
            catch (Exception ex) { Programa.Log("Remover: " + ex.Message); }
        }
    }
}
