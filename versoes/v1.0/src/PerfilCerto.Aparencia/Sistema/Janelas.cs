using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace MacShell
{
    class JanelaAberta
    {
        public IntPtr H;
        public string Caminho;   // exe do programa (ou null, se nao deu para descobrir)
        public string Chave;     // agrupa as janelas do mesmo programa
        public string Nome;      // nome a mostrar quando nao ha exe
    }

    static class Janelas
    {
        static readonly Dictionary<string, string> nomes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Mesmas regras da barra de tarefas: janelas visiveis, sem dono, que nao sao de ferramenta
        public static List<JanelaAberta> Listar(uint meuPid)
        {
            var lista = new List<JanelaAberta>();
            Native.EnumWindows((h, p) =>
            {
                try
                {
                    if (!Native.IsWindowVisible(h)) return true;
                    if (Native.GetWindow(h, 4) != IntPtr.Zero) return true;            // GW_OWNER
                    int ex = Native.GetWindowLong(h, -20);
                    if ((ex & 0x80) != 0) return true;                                 // WS_EX_TOOLWINDOW
                    if (Encoberta(h)) return true;
                    if (Native.GetWindowTextLength(h) == 0) return true;
                    string cls = Native.Classe(h);
                    if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") return true;
                    uint pid;
                    Native.GetWindowThreadProcessId(h, out pid);
                    if (pid == meuPid) return true;
                    string cam = Native.CaminhoProcesso(pid);
                    if (cam == null) return true;
                    var j = new JanelaAberta { H = h, Caminho = cam, Chave = cam.ToLowerInvariant() };
                    if (Path.GetFileName(cam).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        // Apps da Microsoft Store: o programa de verdade fica numa janela filha
                        string real = CaminhoUwp(h, pid, out _);
                        if (real != null) { j.Caminho = real; j.Chave = real.ToLowerInvariant(); }
                        else
                        {
                            string t = Native.Titulo(h);
                            j.Caminho = null;
                            j.Nome = t;
                            j.Chave = "uwp:" + t.ToLowerInvariant();
                        }
                    }
                    lista.Add(j);
                }
                catch { }
                return true;
            }, IntPtr.Zero);
            return lista;
        }

        // Visivel para o Windows, mas fora da tela: app da Store suspenso ou outra área de trabalho virtual
        static bool Encoberta(IntPtr h)
        {
            int oculta;
            return Native.DwmGetWindowAttribute(h, 14, out oculta, 4) == 0 && oculta != 0;   // DWMWA_CLOAKED
        }

        // Maximizada e à vista, mesmo que não seja a janela da frente. As que deixam o clique passar
        // (WS_EX_TRANSPARENT) são sobreposições: a área de trabalho continua aparecendo atrás delas.
        public static bool CobreOMonitor(IntPtr h) =>
            Native.IsZoomed(h) && Native.IsWindowVisible(h) && !Native.IsIconic(h)
            && (Native.GetWindowLong(h, -20) & 0x20) == 0 && !Encoberta(h);

        // Os monitores em que a área de trabalho está atrás de uma janela maximizada
        public static HashSet<IntPtr> MonitoresCobertos()
        {
            var monitores = new HashSet<IntPtr>();
            Native.EnumWindows((h, p) =>
            {
                if (CobreOMonitor(h)) monitores.Add(Native.MonitorFromWindow(h, 2));   // MONITOR_DEFAULTTONEAREST
                return true;
            }, IntPtr.Zero);
            return monitores;
        }

        // Há uma janela maximizada no mesmo monitor desta, que fica no fundo. Na outra tela não conta.
        public static bool AtrasDeMaximizada(IntPtr doFundo) =>
            AtrasDeMaximizada(Native.MonitorFromWindow(doFundo, 2), MonitoresCobertos());   // MONITOR_DEFAULTTONEAREST

        internal static bool AtrasDeMaximizada(IntPtr monitor, HashSet<IntPtr> cobertos) => cobertos.Contains(monitor);

        // Ninguém vê a área de trabalho: cada monitor tem uma janela maximizada, ou o programa da frente em
        // tela cheia. Tela cheia que não está na frente não conta: o vídeo só deixa de fechar.
        public static bool TudoCoberto(IntPtr monitorTelaCheia) =>
            TudoCoberto(Tela.Listar().Select(t => t.H), MonitoresCobertos(), monitorTelaCheia);

        internal static bool TudoCoberto(IEnumerable<IntPtr> monitores, HashSet<IntPtr> cobertos, IntPtr monitorTelaCheia) =>
            monitores.All(m => m == monitorTelaCheia || cobertos.Contains(m));

        public static string CaminhoDaJanela(IntPtr h)
        {
            return ProgramaReal(h, out _);
        }

        // O programa de verdade da janela: nos apps da loja, ela é do Windows (ApplicationFrameHost) e o app fica dentro
        public static string ProgramaReal(IntPtr h, out uint pid)
        {
            pid = 0;
            if (h == IntPtr.Zero) return null;
            Native.GetWindowThreadProcessId(h, out pid);
            string cam = Native.CaminhoProcesso(pid);
            if (cam != null && Path.GetFileName(cam).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
            {
                uint pidReal;
                string real = CaminhoUwp(h, pid, out pidReal);
                if (real != null)
                {
                    cam = real;
                    pid = pidReal;
                }
            }
            return cam;
        }

        static string CaminhoUwp(IntPtr h, uint pidMoldura, out uint pidReal)
        {
            string achado = null;
            uint pidAchado = 0;
            Native.EnumChildWindows(h, (f, p) =>
            {
                uint pid;
                Native.GetWindowThreadProcessId(f, out pid);
                if (pid != pidMoldura)
                {
                    achado = Native.CaminhoProcesso(pid);
                    pidAchado = pid;
                    if (achado != null) return false;
                }
                return true;
            }, IntPtr.Zero);
            pidReal = pidAchado;
            return achado;
        }

        // Diz se um app fixado no dock (caminho do dock.txt) e o mesmo programa de uma janela aberta
        public static bool Corresponde(string fixo, string exe)
        {
            if (string.IsNullOrEmpty(fixo) || string.IsNullOrEmpty(exe)) return false;
            if (fixo.Equals(exe, StringComparison.OrdinalIgnoreCase) || AppDaLoja.Mesmo(fixo, exe)) return true;
            const string prefixo = "shell:AppsFolder\\";
            if (!fixo.StartsWith(prefixo, StringComparison.OrdinalIgnoreCase)) return false;
            string id = fixo.Substring(prefixo.Length);
            if (id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return exe.EndsWith("\\" + Path.GetFileName(id), StringComparison.OrdinalIgnoreCase);
            int c = id.IndexOfAny(new[] { '_', '!' });
            string familia = c > 0 ? id.Substring(0, c) : id;
            if (familia.Length >= 6 && exe.IndexOf(familia, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            int ponto = familia.LastIndexOf('.');
            string fim = ponto >= 0 ? familia.Substring(ponto + 1) : familia;
            return fim.Length >= 8 && exe.IndexOf(fim, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static string NomeDoExe(string caminho)
        {
            string nome;
            if (nomes.TryGetValue(caminho, out nome)) return nome;
            if (Path.GetFileName(caminho).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)) nome = "Explorador de Arquivos";
            else
            {
                try
                {
                    var info = FileVersionInfo.GetVersionInfo(caminho);
                    nome = (info.FileDescription ?? "").Trim();
                    if (nome.Length == 0) nome = (info.ProductName ?? "").Trim();
                }
                catch { nome = ""; }
                if (nome.Length == 0) nome = Path.GetFileNameWithoutExtension(caminho);
            }
            nomes[caminho] = nome;
            return nome;
        }

        static readonly string[] ignorar =
        {
            "helper", "update", "crash", "webview", "service", "svc", "host", "broker", "elevat",
            "install", "setup", "runtime", "renderer", "gpu", "utility", "launcherhelper", "macshell"
        };

        // Programas rodando sem janela visivel (normalmente os que ficam na bandeja do Windows)
        public static List<string> SegundoPlano(uint meuPid, uint pidDoPapel)
        {
            var visiveis = new HashSet<string>(Listar(meuPid).Where(j => j.Caminho != null).Select(j => j.Caminho), StringComparer.OrdinalIgnoreCase);
            var pids = new HashSet<uint>();
            Native.EnumWindows((h, p) =>
            {
                uint pid;
                Native.GetWindowThreadProcessId(h, out pid);
                pids.Add(pid);
                return true;
            }, IntPtr.Zero);

            string windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var achados = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var nomesVistos = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
            var ocultos = Ocultos();
            foreach (uint pid in pids)
            {
                if (pid == meuPid || pid == pidDoPapel || pid == 0) continue;
                string cam = Native.CaminhoProcesso(pid);
                if (cam == null || visiveis.Contains(cam) || achados.Contains(cam)) continue;
                if (cam.StartsWith(windir, StringComparison.OrdinalIgnoreCase)) continue;
                if (cam.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                string arq = Path.GetFileNameWithoutExtension(cam).ToLowerInvariant();
                if (ignorar.Any(x => arq.Contains(x))) continue;
                string nome = NomeDoExe(cam);
                if (ocultos.Contains(nome) || !nomesVistos.Add(nome)) continue;   // um icone por programa
                achados.Add(cam);
            }
            return achados.OrderBy(c => NomeDoExe(c), StringComparer.CurrentCultureIgnoreCase).Take(12).ToList();
        }

        public static string ArquivoOcultos { get { return Path.Combine(Programa.Pasta, "bandeja_ocultos.txt"); } }

        static HashSet<string> ocultosLidos;
        static DateTime ocultosData;

        static HashSet<string> Ocultos()
        {
            DateTime data = File.Exists(ArquivoOcultos) ? File.GetLastWriteTimeUtc(ArquivoOcultos) : DateTime.MinValue;
            if (ocultosLidos != null && data == ocultosData) return ocultosLidos;
            var s = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
            try
            {
                if (data != DateTime.MinValue)
                    foreach (var l in File.ReadAllLines(ArquivoOcultos))
                        if (l.Trim().Length > 0 && !l.TrimStart().StartsWith("#")) s.Add(l.Trim());
            }
            catch { }
            ocultosLidos = s;
            ocultosData = data;
            return s;
        }

        public static void Ocultar(string nome)
        {
            try
            {
                if (!File.Exists(ArquivoOcultos))
                    File.WriteAllText(ArquivoOcultos, "# Programas escondidos da barra superior (um por linha). Apague uma linha para mostrar de novo.\r\n", new UTF8Encoding(true));
                File.AppendAllText(ArquivoOcultos, nome + "\r\n", new UTF8Encoding(false));
            }
            catch { }
        }

        public static void MostrarOcultos()
        {
            try { File.Delete(ArquivoOcultos); } catch { }
        }

        // Clique no icone: traz a janela para frente; se ja esta na frente, minimiza;
        // com varias janelas, alterna entre elas
        public static void Ciclar(List<IntPtr> hs)
        {
            if (hs.Count == 0) return;
            IntPtr frente = Native.GetForegroundWindow();
            int i = hs.IndexOf(frente);
            if (DeveMinimizar(hs.Count, i, Native.IsIconic(frente)))
            {
                Mudar(hs[0], Minimizar, PedirMinimizar);
                return;
            }
            TrazerParaFrente(hs[(i + 1) % hs.Count]);
        }

        // Um programa que demora a atender pode estar na frente e ainda minimizado: aí o clique é para abrir
        internal static bool DeveMinimizar(int janelas, int posicaoDaFrente, bool minimizada) =>
            janelas == 1 && posicaoDaFrente == 0 && !minimizada;

        const int Minimizar = 6, Restaurar = 9;                         // SW_MINIMIZE, SW_RESTORE
        const int PedirMinimizar = 0xF020, PedirRestaurar = 0xF120;     // SC_MINIMIZE, SC_RESTORE
        const int AcessoNegado = 5;                                     // ERROR_ACCESS_DENIED

        // Abre a janela se estiver minimizada e a poe na frente das outras
        public static void TrazerParaFrente(IntPtr h)
        {
            if (Native.IsIconic(h)) Mudar(h, Restaurar, PedirRestaurar);
            Native.SetForegroundWindow(h);
        }

        static void Mudar(IntPtr h, int comando, int pedido)
        {
            int erro = Mudar(() => Native.ShowWindow(h, comando) ? 0 : Marshal.GetLastWin32Error(),
                             () => Native.PostMessage(h, 0x112, (IntPtr)pedido, IntPtr.Zero) ? 0 : Marshal.GetLastWin32Error());   // WM_SYSCOMMAND
            if (erro != 0) Programa.Log("Janela: o Windows recusou o pedido 0x" + pedido.ToString("X") + " (erro " + erro + ")");
        }

        // O Windows nega o ShowWindow quando a janela é de um programa com administrador, e a barra roda sem.
        // O pedido do menu da janela passa (visto no Windows 11 26300 com o Gerenciador de Tarefas em 25/12/2026;
        // a Microsoft não documenta essa diferença). Só no acesso negado: numa janela que já voltou maximizada,
        // o pedido de restaurar a encolheria. Devolve o erro que sobrou; 0 = feito ou pedido.
        internal static int Mudar(Func<int> mostrar, Func<int> pedir) => mostrar() == AcessoNegado ? pedir() : 0;
    }
}
