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
    class AppIndexado
    {
        public string Nome, NomeBusca, Caminho;
    }

    static class IndiceApps
    {
        public static List<AppIndexado> Lista = new List<AppIndexado>();
        public static DateTime Em = DateTime.MinValue;

        public static string SemAcento(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char c in s.Normalize(NormalizationForm.FormD))
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
            return sb.ToString().ToLowerInvariant();
        }

        static readonly string[] extensoesLixo = { ".url", ".chm", ".pdf", ".txt", ".htm", ".html", ".rtf", ".md", ".xml", ".hlp" };
        static readonly string[] nomesLixo =
        {
            "uninstall", "desinstalar", "documentation", "documentacao", "release notes", "readme", "leia-me", "leiame",
            "website", "web site", "help", "ajuda", "manual", "license", "licenca", "faq", "changelog", "what's new"
        };

        // Links, documentacao e notas de versao nao sao apps: ficam fora da lista
        static bool EhLixo(string nomeBusca, string caminho)
        {
            string c = caminho.ToLowerInvariant();
            if (c.StartsWith("http:") || c.StartsWith("https:")) return true;
            if (extensoesLixo.Any(x => c.EndsWith(x))) return true;
            return nomesLixo.Any(x => nomeBusca.Contains(x));
        }

        static string ArquivoOcultos { get { return Path.Combine(Programa.Pasta, "apps_ocultos.txt"); } }

        static HashSet<string> LerOcultos()
        {
            var s = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
            try
            {
                if (File.Exists(ArquivoOcultos))
                    foreach (var l in File.ReadAllLines(ArquivoOcultos))
                        if (l.Trim().Length > 0 && !l.TrimStart().StartsWith("#")) s.Add(l.Trim());
            }
            catch { }
            return s;
        }

        public static int QuantidadeOcultos() { return LerOcultos().Count; }

        public static void Ocultar(string nome)
        {
            try
            {
                if (!File.Exists(ArquivoOcultos))
                    File.WriteAllText(ArquivoOcultos, "# Apps escondidos do menu de aplicativos (um por linha)\r\n", new UTF8Encoding(true));
                File.AppendAllText(ArquivoOcultos, nome + "\r\n", new UTF8Encoding(false));
            }
            catch { }
            Lista = Lista.Where(a => !string.Equals(a.Nome, nome, StringComparison.CurrentCultureIgnoreCase)).ToList();
        }

        public static void MostrarOcultos()
        {
            try { File.Delete(ArquivoOcultos); } catch { }
        }

        static DateTime verificadoEm = DateTime.MinValue;
        static string assinatura = "";
        static bool lendo;

        public static void AtualizarSeVelho(double minutos, Action depois)
        {
            if ((DateTime.Now - verificadoEm).TotalMinutes > minutos) Atualizar(false, depois);
        }

        // Le a lista numa thread separada e entrega o resultado na thread da tela.
        // "depois" roda quando a lista estiver pronta (so se ela mudou, a nao ser com forcar).
        public static void Atualizar(bool forcar = false, Action depois = null)
        {
            if (lendo) return;
            lendo = true;
            verificadoEm = DateTime.Now;
            var tela = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            var t = new Thread(() =>
            {
                List<AppIndexado> lidos = null;
                try { lidos = Ler(); }
                catch (Exception ex) { Programa.Log("Indexar: " + ex.Message); }
                tela.BeginInvoke(new Action(() =>
                {
                    lendo = false;
                    if (Aplicar(lidos, forcar) && depois != null)
                    {
                        try { depois(); } catch (Exception ex) { Programa.Log("Indexar: " + ex.Message); }
                    }
                }));
            });
            t.SetApartmentState(ApartmentState.STA);   // o Shell.Application exige
            t.IsBackground = true;
            t.Priority = ThreadPriority.BelowNormal;
            t.Start();
        }

        // Pasta "Todos os apps" do Windows: inclui programas normais e apps da Microsoft Store
        static List<AppIndexado> Ler()
        {
            var novo = new List<AppIndexado>();
            var vistos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ocultos = LerOcultos();
            object sh = null, pasta = null, itens = null;
            try
            {
                sh = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                pasta = ((dynamic)sh).NameSpace("shell:::{4234d49b-0245-4df3-b780-3893943456e1}");
                itens = ((dynamic)pasta).Items();
                int n = ((dynamic)itens).Count;
                for (int i = 0; i < n; i++)
                {
                    object item = ((dynamic)itens).Item(i);
                    try
                    {
                        string nome = ((dynamic)item).Name;
                        string cam = ((dynamic)item).Path;
                        if (string.IsNullOrEmpty(nome) || string.IsNullOrEmpty(cam)) continue;
                        string nb = SemAcento(nome);
                        if (EhLixo(nb, cam) || ocultos.Contains(nome)) continue;
                        if (!vistos.Add(nome + "|" + cam)) continue;
                        novo.Add(new AppIndexado { Nome = nome, NomeBusca = nb, Caminho = "shell:AppsFolder\\" + cam });
                    }
                    finally { Soltar(item); }
                }
            }
            finally
            {
                Soltar(itens);
                Soltar(pasta);
                Soltar(sh);
            }
            return novo;
        }

        // Devolve o objeto do Windows na hora, em vez de esperar o coletor de lixo
        static void Soltar(object o)
        {
            try { if (o != null && Marshal.IsComObject(o)) Marshal.FinalReleaseComObject(o); } catch { }
        }

        static bool Aplicar(List<AppIndexado> novo, bool forcar)
        {
            if (novo == null || novo.Count == 0) return false;
            var ordenada = novo.OrderBy(x => x.Nome, StringComparer.CurrentCultureIgnoreCase).ToList();
            string nova = string.Join("|", ordenada.Select(x => x.Nome + ">" + x.Caminho));
            if (!forcar && nova == assinatura) return false;   // so avisa que mudou quando mudou de verdade
            assinatura = nova;
            Lista = ordenada;
            Em = DateTime.Now;
            return true;
        }
    }
}
