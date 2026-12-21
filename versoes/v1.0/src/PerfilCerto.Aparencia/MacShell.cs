// MacShell - dock, barra superior e busca no estilo macOS para Windows 11.
// Agora faz parte do PerfilCerto (aba Ajustes, Aparencia): roda num processo separado, o mesmo
// .exe aberto com "--aparencia". Os arquivos do usuario (config.txt, dock.txt, logo, papel de
// parede) continuam em %LOCALAPPDATA%\MacShell.
//
// Desempenho: roda com prioridade "abaixo do normal", nao faz nada pesado em segundo plano
// e se esconde sozinho quando um jogo ou video fica em tela cheia.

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
    // ------------------------------------------------------------------ Programa
    public static class Programa
    {
        /// <summary>O argumento que abre o MacShell dentro do .exe do PerfilCerto.</summary>
        public const string Modo = "--aparencia";

        public static string Pasta;

        /// <summary>O .exe em execucao (num .exe unico, Assembly.Location vem vazio).</summary>
        public static string Exe { get { return Environment.ProcessPath; } }
        static EventWaitHandle eventoSair;

        [DllImport("user32.dll")] static extern IntPtr GetThreadDpiAwarenessContext();
        [DllImport("user32.dll")] static extern int GetAwarenessFromDpiAwarenessContext(IntPtr contexto);

        /// <summary>
        /// Chamado pelo Main do PerfilCerto quando o primeiro argumento e "--aparencia"
        /// (args sem ele). Quem chama precisa ser [STAThread].
        /// </summary>
        public static int Rodar(string[] args)
        {
            Pasta = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MacShell");
            try { Directory.CreateDirectory(Pasta); } catch { }
            // O app.manifest do PerfilCerto liga o modo "por monitor" (coordenadas reais em todos os monitores).
            // Aqui so registramos o modo em uso: 2 = por monitor.
            string dpiInfo;
            try { dpiInfo = "modo=" + GetAwarenessFromDpiAwarenessContext(GetThreadDpiAwarenessContext()); }
            catch (Exception ex) { dpiInfo = ex.Message; }

            // "--aparencia --vigia" e o processo pequeno que devolve a barra do Windows se o MacShell cair
            if (args.Length >= 3 && args[0] == "--vigia")
            {
                Vigia.Rodar(args[1], args[2]);
                return 0;
            }

            // "--aparencia --sair" fecha a copia que esta rodando (o sinal e o mesmo do MacShell.exe antigo e do Desfazer.ps1)
            if (args.Length > 0 && args[0] == "--sair")
            {
                try { EventWaitHandle.OpenExisting("MacShell_Sair_v1").Set(); } catch { }
                return 0;
            }

            bool novo;
            var mutex = new Mutex(true, "MacShell_Instancia_v1", out novo);
            if (!novo)
            {
                // "--esperar" e usado pelo Recarregar: espera a copia antiga fechar
                if (args.Length > 0 && args[0] == "--esperar")
                {
                    try { if (!mutex.WaitOne(8000)) return 0; }
                    catch (AbandonedMutexException) { }
                }
                else return 0;
            }

            try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            Log("DPI: " + dpiInfo);

            var app = new Application();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var shell = new ShellMac();

            app.DispatcherUnhandledException += (s, e) => { Log(e.Exception.ToString()); e.Handled = true; };
            AppDomain.CurrentDomain.UnhandledException += (s, e) => { Log(e.ExceptionObject.ToString()); shell.Limpar(); };
            app.SessionEnding += (s, e) => shell.Limpar();
            app.Exit += (s, e) => shell.Limpar();
            app.Startup += (s, e) => shell.Iniciar();

            eventoSair = new EventWaitHandle(false, EventResetMode.AutoReset, "MacShell_Sair_v1");
            var t = new Thread(() =>
            {
                eventoSair.WaitOne();
                app.Dispatcher.BeginInvoke(new Action(() => { shell.Limpar(); app.Shutdown(); }));
                // Se o desligamento do WPF nao terminar (ja aconteceu com o .exe trocado por uma atualizacao:
                // faltou um arquivo no meio do caminho), sai assim mesmo; a barra do Windows ja voltou no Limpar
                Thread.Sleep(6000);
                Log("Saida: o desligamento nao terminou em 6 s; encerrando");
                Environment.Exit(0);
            });
            t.IsBackground = true;
            t.Start();

            app.Run();
            GC.KeepAlive(mutex);
            return 0;
        }

        public static void Log(string msg)
        {
            try
            {
                string arq = Path.Combine(Pasta, "macshell.log");
                // O log nao cresce para sempre: passando de 512 KB, o antigo vira macshell.old.log
                var info = new FileInfo(arq);
                if (info.Exists && info.Length > 512 * 1024)
                {
                    string velho = Path.Combine(Pasta, "macshell.old.log");
                    if (File.Exists(velho)) File.Delete(velho);
                    File.Move(arq, velho);
                }
                File.AppendAllText(arq, DateTime.Now.ToString("s") + " " + msg + Environment.NewLine);
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------ Vigia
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

    // ------------------------------------------------------------------ Configuracao
    class Config
    {
        public bool Escuro = true;
        public bool Animacoes = true;
        public int TamanhoIcone = 48;
        public bool EsconderBarraWindows = true;
        public bool MostrarBateria = true;
        public bool IconesColoridos = false;
        public int MaxIconesBarra = 6;
        public bool Widgets = true;
        public bool TeclaWindowsAbreApps = true;
        public bool EncolherDockMaximizado = true;
        public bool EsconderDockMaximizado = true;
        public bool LogoMonocromatico = true;
        public int TamanhoIconeMaximizado = 32;
        public string PapelAnimado = "";            // vídeo em loop atrás dos ícones (vazio: desligado)
        public bool PapelAnimadoPausaNaBateria = true;
        public string PapelAnimadoModo = "";

        public static string Arquivo { get { return Path.Combine(Programa.Pasta, "config.txt"); } }

        public static Config Carregar()
        {
            var c = new Config();
            try
            {
                if (!File.Exists(Arquivo))
                {
                    File.WriteAllText(Arquivo,
                        "# Configuracoes do MacShell\r\n" +
                        "# Depois de salvar, clique com o botao direito no dock > Recarregar\r\n\r\n" +
                        "# tema: escuro ou claro\r\ntema=escuro\r\n\r\n" +
                        "# animacoes: sim ou nao (icones crescem ao passar o mouse)\r\nanimacoes=sim\r\n\r\n" +
                        "# tamanho dos icones do dock, de 32 a 72\r\ntamanho_icone=48\r\n\r\n" +
                        "# esconder a barra de tarefas do Windows enquanto o MacShell estiver aberto\r\n" +
                        "esconder_barra_windows=sim\r\n\r\n" +
                        "# mostrar a porcentagem da bateria na barra superior\r\nbateria=sim\r\n\r\n" +
                        "# icones da barra superior coloridos (sim) ou em tons de cinza como no Mac (nao)\r\nicones_coloridos=nao\r\n\r\n" +
                        "# quantos icones de programas em segundo plano aparecem na barra (o resto vai para o botao +)\r\nmax_icones_barra=6\r\n\r\n" +
                        "# widgets de desempenho (CPU, memoria, GPU, disco e rede) na area de trabalho\r\nwidgets=sim\r\n\r\n" +
                        "# tecla Windows sozinha: sim abre o menu de apps do MacShell, nao abre o Iniciar do Windows\r\ntecla_windows_abre_apps=sim\r\n\r\n" +
                        "# encolher o dock quando a janela da frente estiver maximizada, e o tamanho dos icones nesse caso\r\n" +
                        "encolher_dock_maximizado=sim\r\ntamanho_icone_maximizado=32\r\n\r\n" +
                        "# esconder o dock quando a janela da frente estiver maximizada (aparece ao encostar o mouse embaixo)\r\n" +
                        "esconder_dock_maximizado=sim\r\n",
                        new UTF8Encoding(true));
                }
                foreach (var linha in File.ReadAllLines(Arquivo))
                {
                    var l = linha.Trim();
                    if (l.Length == 0 || l.StartsWith("#")) continue;
                    int i = l.IndexOf('=');
                    if (i < 0) continue;
                    string k = l.Substring(0, i).Trim().ToLowerInvariant();
                    string bruto = l.Substring(i + 1).Trim();
                    string v = bruto.ToLowerInvariant();
                    bool sim = v == "sim" || v == "s" || v == "true" || v == "1";
                    if (k == "tema") c.Escuro = v != "claro";
                    else if (k == "animacoes") c.Animacoes = sim;
                    else if (k == "tamanho_icone")
                    {
                        int n;
                        if (int.TryParse(v, out n)) c.TamanhoIcone = Math.Max(32, Math.Min(72, n));
                    }
                    else if (k == "esconder_barra_windows") c.EsconderBarraWindows = sim;
                    else if (k == "bateria") c.MostrarBateria = sim;
                    else if (k == "icones_coloridos") c.IconesColoridos = sim;
                    else if (k == "widgets") c.Widgets = sim;
                    else if (k == "tecla_windows_abre_apps") c.TeclaWindowsAbreApps = sim;
                    else if (k == "encolher_dock_maximizado") c.EncolherDockMaximizado = sim;
                    else if (k == "esconder_dock_maximizado") c.EsconderDockMaximizado = sim;
                    else if (k == "logo_monocromatico") c.LogoMonocromatico = sim;
                    else if (k == "papel_animado") c.PapelAnimado = bruto;
                    else if (k == "papel_animado_bateria") c.PapelAnimadoPausaNaBateria = v != "tocar";
                    else if (k == "papel_animado_modo") c.PapelAnimadoModo = v;
                    else if (k == "tamanho_icone_maximizado")
                    {
                        int n;
                        if (int.TryParse(v, out n)) c.TamanhoIconeMaximizado = Math.Max(24, Math.Min(72, n));
                    }
                    else if (k == "max_icones_barra")
                    {
                        int n;
                        if (int.TryParse(v, out n)) c.MaxIconesBarra = Math.Max(0, Math.Min(20, n));
                    }
                }
            }
            catch (Exception ex) { Programa.Log("Config: " + ex.Message); }
            return c;
        }
    }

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

    // ------------------------------------------------------------------ Tema
    class Tema
    {
        public Brush FundoBarra, FundoDock, Borda, Texto, TextoFraco, Destaque, FundoBusca, Selecao, Ponto, Divisor, FundoMenu, FundoWidget, FundoApps, VeuApps;

        static SolidColorBrush B(byte a, byte r, byte g, byte b)
        {
            var x = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            x.Freeze();
            return x;
        }

        public static Tema Criar(bool escuro)
        {
            var t = new Tema();
            if (escuro)
            {
                t.FundoBarra = B(0xC0, 0x1C, 0x1C, 0x1E);
                t.Divisor = B(0x70, 0xFF, 0xFF, 0xFF);
                t.FundoMenu = B(0xF5, 0x2B, 0x2B, 0x2E);
                t.FundoWidget = B(0xB8, 0x1E, 0x1E, 0x21);
                t.FundoApps = B(0xD8, 0x10, 0x10, 0x14);
                t.VeuApps = B(0x8C, 0x08, 0x08, 0x0C);
                t.FundoDock = B(0xBF, 0x2A, 0x2A, 0x2E);
                t.Borda = B(0x40, 0xFF, 0xFF, 0xFF);
                t.Texto = B(0xFF, 0xF5, 0xF5, 0xF7);
                t.TextoFraco = B(0xFF, 0xA1, 0xA1, 0xA6);
                t.Destaque = B(0x38, 0xFF, 0xFF, 0xFF);
                t.FundoBusca = B(0xF2, 0x24, 0x24, 0x26);
                t.Ponto = B(0xE6, 0xFF, 0xFF, 0xFF);
            }
            else
            {
                t.FundoBarra = B(0xD0, 0xF5, 0xF5, 0xF7);
                t.Divisor = B(0x55, 0x00, 0x00, 0x00);
                t.FundoMenu = B(0xF8, 0xF7, 0xF7, 0xF9);
                t.FundoWidget = B(0xC7, 0xFA, 0xFA, 0xFC);
                t.FundoApps = B(0xD8, 0xEE, 0xEE, 0xF2);
                t.VeuApps = B(0x80, 0xF5, 0xF5, 0xF7);
                t.FundoDock = B(0xCC, 0xF2, 0xF2, 0xF5);
                t.Borda = B(0x2A, 0x00, 0x00, 0x00);
                t.Texto = B(0xFF, 0x1D, 0x1D, 0x1F);
                t.TextoFraco = B(0xFF, 0x6E, 0x6E, 0x73);
                t.Destaque = B(0x22, 0x00, 0x00, 0x00);
                t.FundoBusca = B(0xF5, 0xF7, 0xF7, 0xF9);
                t.Ponto = B(0xCC, 0x00, 0x00, 0x00);
            }
            t.Selecao = B(0xFF, 0x0A, 0x84, 0xFF);
            return t;
        }
    }

    static class Estilo
    {
        public static readonly FontFamily Fonte = new FontFamily("Segoe UI Variable Text, Segoe UI");
        public static readonly FontFamily FonteIcones = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        public static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    }

    // ------------------------------------------------------------------ Windows (P/Invoke)
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(Native.SIZE size, int flags, out IntPtr phbm);
    }

    static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int left, top, right, bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct SIZE { public int cx, cy; }

        [StructLayout(LayoutKind.Sequential)]
        public struct APPBARDATA
        {
            public int cbSize;
            public IntPtr hWnd;
            public uint uCallbackMessage;
            public uint uEdge;
            public RECT rc;
            public IntPtr lParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
            public int BatteryLifeTime, BatteryFullLifeTime;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAP
        {
            public int bmType, bmWidth, bmHeight, bmWidthBytes;
            public ushort bmPlanes, bmBitsPixel;
            public IntPtr bmBits;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth, biHeight;
            public ushort biPlanes, biBitCount;
            public uint biCompression, biSizeImage;
            public int biXPelsPerMeter, biYPelsPerMeter;
            public uint biClrUsed, biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct WINDOWPOS { public IntPtr hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr depois, int x, int y, int cx, int cy, uint flags);

        public delegate bool EnumProc(IntPtr h, IntPtr p);
        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int x, y; }
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromPoint(POINT p, uint flags);
        [DllImport("shcore.dll")] public static extern int GetDpiForMonitor(IntPtr monitor, int tipo, out uint x, out uint y);

        // Quanto este monitor deve encolher ou crescer em relacao a escala com que o MacShell desenha
        public static double FatorDoMonitor(IntPtr monitor, double escalaSistema)
        {
            try
            {
                uint x, y;
                if (GetDpiForMonitor(monitor, 0, out x, out y) == 0 && x > 0 && escalaSistema > 0)
                    return (x / 96.0) / escalaSistema;
            }
            catch { }
            return 1.0;
        }

        public static IntPtr MonitorDoMouse()
        {
            POINT p;
            GetCursorPos(out p);
            return MonitorFromPoint(p, 2);
        }
        [DllImport("user32.dll", SetLastError = true)] public static extern bool SystemParametersInfo(uint acao, uint param, ref RECT valor, uint flags);
        public delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref RECT r, IntPtr dados);
        [DllImport("user32.dll")] public static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr recorte, MonitorEnumProc f, IntPtr dados);
        [DllImport("user32.dll")] public static extern bool RegisterShellHookWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool DeregisterShellHookWindow(IntPtr h);

        public delegate IntPtr LowLevelProc(int codigo, IntPtr w, IntPtr l);
        [StructLayout(LayoutKind.Sequential)]
        public struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Sequential)]
        public struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; }
        [DllImport("user32.dll")] public static extern int GetMessage(out MSG m, IntPtr h, uint min, uint max);
        [DllImport("user32.dll")] public static extern bool PostThreadMessage(uint thread, uint msg, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] public static extern IntPtr SetWindowsHookEx(int id, LowLevelProc f, IntPtr modulo, uint thread);
        [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr h, int codigo, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string nome);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc f, IntPtr p);
        [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr pai, EnumProc f, IntPtr p);
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] public static extern int GetWindowTextLength(IntPtr h);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int atributo, out int valor, int tamanho);

        public delegate void WinEventProc(IntPtr hook, uint evento, IntPtr hwnd, int idObject, int idChild, uint thread, uint tempo);

        [DllImport("shell32.dll")] public static extern IntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        public static extern void SHCreateItemFromParsingName(string path, IntPtr pbc,
            [MarshalAs(UnmanagedType.LPStruct)] Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string s);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
        [DllImport("user32.dll")] public static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int idx);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr h, int idx, int val);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll")] public static extern int GetSystemMetrics(int idx);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr pai, IntPtr depois, string cls, string title);
        [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr hmod, WinEventProc proc, uint pid, uint tid, uint flags);
        [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);

        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr h);
        [DllImport("gdi32.dll")] public static extern int GetObject(IntPtr h, int tamanho, ref BITMAP bmp);
        [DllImport("gdi32.dll")] public static extern int GetDIBits(IntPtr dc, IntPtr hbm, uint inicio, uint linhas, byte[] bits, ref BITMAPINFOHEADER bi, uint uso);

        [DllImport("kernel32.dll")] public static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS s);
        [DllImport("kernel32.dll")] public static extern IntPtr OpenProcess(uint acesso, bool herdar, uint pid);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder sb, ref int tamanho);

        public static string Classe(IntPtr h)
        {
            var sb = new StringBuilder(256);
            GetClassName(h, sb, sb.Capacity);
            return sb.ToString();
        }

        public static string Titulo(IntPtr h)
        {
            var sb = new StringBuilder(512);
            GetWindowText(h, sb, sb.Capacity);
            return sb.ToString();
        }

        public static string CaminhoProcesso(uint pid)
        {
            IntPtr hp = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
            if (hp == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int tam = sb.Capacity;
                return QueryFullProcessImageName(hp, 0, sb, ref tam) ? sb.ToString() : null;
            }
            finally { CloseHandle(hp); }
        }
    }

    static class JanelaUtil
    {
        public static IntPtr Handle(Window w) { return new WindowInteropHelper(w).EnsureHandle(); }

        // Nao rouba o foco ao clicar e nao aparece no Alt+Tab
        public static void SemAtivacao(Window w)
        {
            IntPtr h = Handle(w);
            int ex = Native.GetWindowLong(h, -20);
            Native.SetWindowLong(h, -20, ex | 0x08000000 | 0x00000080);
        }

        public static double Escala(Window w)
        {
            try
            {
                var src = HwndSource.FromHwnd(Handle(w));
                if (src != null && src.CompositionTarget != null) return src.CompositionTarget.TransformToDevice.M11;
            }
            catch { }
            return 1.0;
        }

        public static Window Nova(string titulo, Brush fundo)
        {
            var w = new Window();
            w.Title = titulo;
            w.WindowStyle = WindowStyle.None;
            w.AllowsTransparency = true;
            w.Background = fundo;
            w.Topmost = true;
            w.ShowInTaskbar = false;
            w.ResizeMode = ResizeMode.NoResize;
            w.ShowActivated = false;
            w.UseLayoutRounding = true;
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);
            return w;
        }
    }

    // ------------------------------------------------------------------ Monitores
    class Tela
    {
        public IntPtr H;
        public Native.RECT Area, Trabalho;
        public bool Principal;

        // Todos os monitores, com o principal primeiro
        public static List<Tela> Listar()
        {
            var lista = new List<Tela>();
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr m, IntPtr hdc, ref Native.RECT r, IntPtr d) =>
            {
                var mi = new Native.MONITORINFO();
                mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO));
                if (Native.GetMonitorInfo(m, ref mi))
                    lista.Add(new Tela { H = m, Area = mi.rcMonitor, Trabalho = mi.rcWork, Principal = (mi.dwFlags & 1) != 0 });
                return true;
            }, IntPtr.Zero);
            return lista.OrderByDescending(x => x.Principal).ThenBy(x => x.Area.left).ToList();
        }
    }

    // ------------------------------------------------------------------ AppBar (reserva espaco na tela)
    class AppBar
    {
        public const uint TOPO = 1, BASE = 3;
        readonly Window janela;
        readonly IntPtr hwnd;
        readonly uint borda;
        double espessuraDip;
        readonly double folgaDip;
        public readonly uint MsgCallback;
        bool registrado, posicionando, temUltimo;
        Native.RECT ultimo;

        readonly Native.RECT monitor;

        public AppBar(Window w, uint borda, double espessuraDip, double folgaDip, string nome, Native.RECT monitor)
        {
            this.monitor = monitor;
            janela = w;
            hwnd = JanelaUtil.Handle(w);
            this.borda = borda;
            this.espessuraDip = espessuraDip;
            this.folgaDip = folgaDip;
            MsgCallback = Native.RegisterWindowMessage("MacShell_AppBar_" + nome);
        }

        public static Native.APPBARDATA Novo(IntPtr h)
        {
            var d = new Native.APPBARDATA();
            d.cbSize = Marshal.SizeOf(typeof(Native.APPBARDATA));
            d.hWnd = h;
            return d;
        }

        public void Registrar()
        {
            var d = Novo(hwnd);
            d.uCallbackMessage = MsgCallback;
            Native.SHAppBarMessage(0, ref d); // ABM_NEW
            registrado = true;
            temUltimo = false;
            Posicionar();
        }

        public int EspessuraPx { get { return (int)Math.Round(espessuraDip * JanelaUtil.Escala(janela)); } }

        public void DefinirEspessura(double dip)
        {
            espessuraDip = dip;
            Posicionar();
        }

        public void Remover()
        {
            if (!registrado) return;
            var d = Novo(hwnd);
            Native.SHAppBarMessage(1, ref d); // ABM_REMOVE
            registrado = false;
        }

        public void Posicionar()
        {
            if (!registrado || posicionando) return;
            posicionando = true;
            try
            {
                double esc = JanelaUtil.Escala(janela);
                int esp = (int)Math.Round(espessuraDip * esc);
                var d = Novo(hwnd);
                d.uEdge = borda;
                d.rc.left = monitor.left;
                d.rc.right = monitor.right;
                if (borda == TOPO) { d.rc.top = monitor.top; d.rc.bottom = monitor.top + esp; }
                else { d.rc.top = monitor.bottom - esp; d.rc.bottom = monitor.bottom; }
                var desejado = d.rc;
                Native.SHAppBarMessage(2, ref d); // ABM_QUERYPOS
                if (borda == TOPO) d.rc.bottom = d.rc.top + esp;
                else d.rc.top = d.rc.bottom - esp;
                // Em outros monitores o Windows as vezes devolve uma posicao fora do lugar:
                // se ele empurrou mais que um pouco, fica a posicao que pedimos
                if (Math.Abs(d.rc.top - desejado.top) > 100 || d.rc.left != desejado.left || d.rc.right != desejado.right)
                    d.rc = desejado;

                if (!temUltimo || d.rc.left != ultimo.left || d.rc.top != ultimo.top ||
                    d.rc.right != ultimo.right || d.rc.bottom != ultimo.bottom)
                {
                    var pedido = d.rc;
                    Native.SHAppBarMessage(3, ref d); // ABM_SETPOS
                    // Se o Windows devolver um retangulo invalido ou muito diferente, vale o que pedimos
                    bool estranho = d.rc.bottom - d.rc.top != pedido.bottom - pedido.top || Math.Abs(d.rc.top - pedido.top) > 100;
                    ultimo = estranho ? pedido : d.rc;
                    temUltimo = true;
                }
                var r = ultimo;
                int folgaPx = (int)Math.Round(folgaDip * esc);
                int topo = r.top, alt = r.bottom - r.top;
                if (borda == BASE) { topo -= folgaPx; alt += folgaPx; }
                // Posiciona direto em pixels do Windows: funciona igual em monitores com escalas diferentes
                Native.SetWindowPos(hwnd, IntPtr.Zero, r.left, topo, r.right - r.left, alt, 0x0004 | 0x0010); // NOZORDER | NOACTIVATE
            }
            catch (Exception ex) { Programa.Log("AppBar: " + ex.Message); }
            finally { posicionando = false; }
        }
    }

    // ------------------------------------------------------------------ Icones
    static class Icones
    {
        static readonly Dictionary<string, ImageSource> cache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        public static ImageSource Obter(string caminho, int px)
        {
            string chave = px + "|" + caminho;
            ImageSource img;
            if (cache.TryGetValue(chave, out img)) return img;
            img = Carregar(caminho, px);
            cache[chave] = img;
            return img;
        }

        public static ImageSource EmCache(string caminho, int px)
        {
            ImageSource img;
            return cache.TryGetValue(px + "|" + caminho, out img) ? img : null;
        }

        static ImageSource Carregar(string caminho, int px)
        {
            IntPtr hbm = IntPtr.Zero;
            try
            {
                IShellItemImageFactory fab;
                Native.SHCreateItemFromParsingName(caminho, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out fab);
                var tam = new Native.SIZE();
                tam.cx = px;
                tam.cy = px;
                int hr = fab.GetImage(tam, 0x4, out hbm); // SIIGBF_ICONONLY
                Marshal.ReleaseComObject(fab);
                if (hr != 0 || hbm == IntPtr.Zero) return null;
                return ParaImagem(hbm);
            }
            catch { return null; }
            finally { if (hbm != IntPtr.Zero) Native.DeleteObject(hbm); }
        }

        static ImageSource ParaImagem(IntPtr hbm)
        {
            var bm = new Native.BITMAP();
            Native.GetObject(hbm, Marshal.SizeOf(typeof(Native.BITMAP)), ref bm);
            int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
            if (w <= 0 || h <= 0) return null;

            var bi = new Native.BITMAPINFOHEADER();
            bi.biSize = (uint)Marshal.SizeOf(typeof(Native.BITMAPINFOHEADER));
            bi.biWidth = w;
            bi.biHeight = -h; // de cima para baixo
            bi.biPlanes = 1;
            bi.biBitCount = 32;
            var px = new byte[w * h * 4];
            IntPtr dc = Native.GetDC(IntPtr.Zero);
            try { Native.GetDIBits(dc, hbm, 0, (uint)h, px, ref bi, 0); }
            finally { Native.ReleaseDC(IntPtr.Zero, dc); }

            bool temAlfa = false;
            for (int i = 3; i < px.Length; i += 4) if (px[i] != 0) { temAlfa = true; break; }
            if (!temAlfa) for (int i = 3; i < px.Length; i += 4) px[i] = 255;

            var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, px, w * 4);
            src.Freeze();
            return src;
        }

        static readonly Dictionary<ImageSource, ImageSource> cinzas = new Dictionary<ImageSource, ImageSource>();

        // Versao em tons de cinza, mantendo a transparencia (estilo dos icones da barra do Mac)
        public static ImageSource Cinza(ImageSource origem)
        {
            var bmp = origem as BitmapSource;
            if (bmp == null) return origem;
            ImageSource pronto;
            if (cinzas.TryGetValue(origem, out pronto)) return pronto;
            try
            {
                var conv = bmp.Format == PixelFormats.Pbgra32 ? bmp : new FormatConvertedBitmap(bmp, PixelFormats.Pbgra32, null, 0);
                int w = conv.PixelWidth, h = conv.PixelHeight;
                var px = new byte[w * h * 4];
                conv.CopyPixels(px, w * 4, 0);
                for (int i = 0; i < px.Length; i += 4)
                {
                    int a = px[i + 3];
                    int lum = (px[i] * 11 + px[i + 1] * 59 + px[i + 2] * 30) / 100;
                    int g = Math.Min(a, lum * 3 / 4 + a / 4);   // clareia um pouco para ler bem no fundo escuro
                    px[i] = px[i + 1] = px[i + 2] = (byte)g;
                }
                var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, px, w * 4);
                src.Freeze();
                pronto = src;
            }
            catch { pronto = origem; }
            cinzas[origem] = pronto;
            return pronto;
        }

        // Icone de reserva: quadrado arredondado com a primeira letra
        public static UIElement Letra(string nome, double tam)
        {
            string l = string.IsNullOrEmpty(nome) ? "?" : nome.Substring(0, 1).ToUpper();
            int hash = 0;
            foreach (char c in (nome ?? "")) hash = hash * 31 + c;
            Color[] cores =
            {
                Color.FromRgb(0x0A, 0x84, 0xFF), Color.FromRgb(0x30, 0xB0, 0x50), Color.FromRgb(0xF0, 0x8A, 0x00),
                Color.FromRgb(0xE5, 0x3E, 0x35), Color.FromRgb(0xA8, 0x4D, 0xE0), Color.FromRgb(0x1C, 0xA8, 0xC8)
            };
            Color c1 = cores[(hash & 0x7FFFFFFF) % cores.Length];
            Color c0 = Color.FromRgb((byte)Math.Min(255, c1.R + 50), (byte)Math.Min(255, c1.G + 50), (byte)Math.Min(255, c1.B + 50));
            var fundo = new LinearGradientBrush(c0, c1, 90);
            fundo.Freeze();
            return new Border
            {
                Width = tam,
                Height = tam,
                CornerRadius = new CornerRadius(tam * 0.23),
                Background = fundo,
                Child = new TextBlock
                {
                    Text = l,
                    Foreground = Brushes.White,
                    FontFamily = Estilo.Fonte,
                    FontSize = tam * 0.48,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
        }
    }

    // ------------------------------------------------------------------ Acoes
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

        public static string NomeProcesso(string caminho)
        {
            if (!caminho.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
            string nome = Path.GetFileNameWithoutExtension(caminho);
            if (nome.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return null;
            return nome;
        }

        // Se o app ja esta aberto, traz a janela para frente em vez de abrir outra copia
        public static bool AtivarSeAberto(string caminho)
        {
            string nome = NomeProcesso(caminho);
            if (nome == null) return false;
            Process[] ps = Process.GetProcessesByName(nome);
            try
            {
                foreach (var p in ps)
                {
                    IntPtr h = p.MainWindowHandle;
                    if (h == IntPtr.Zero) continue;
                    if (Native.IsIconic(h)) Native.ShowWindow(h, 9); // SW_RESTORE
                    Native.SetForegroundWindow(h);
                    return true;
                }
            }
            catch { }
            finally { foreach (var p in ps) p.Dispose(); }
            return false;
        }
    }

    static class Teclas
    {
        public static void Combo(params byte[] teclas)
        {
            foreach (var t in teclas) Native.keybd_event(t, 0, t == 0x5B ? 1u : 0u, UIntPtr.Zero);
            for (int i = teclas.Length - 1; i >= 0; i--)
                Native.keybd_event(teclas[i], 0, (teclas[i] == 0x5B ? 1u : 0u) | 2u, UIntPtr.Zero);
        }
        public static void Iniciar() { Combo(0x5B); }
        public static void ConfigRapidas() { Combo(0x5B, 0x41); }   // Win+A
        public static void Notificacoes() { Combo(0x5B, 0x4E); }    // Win+N
        public static void TodasJanelas() { Combo(0x5B, 0x09); }    // Win+Tab
        public static void AreaDeTrabalho() { Combo(0x5B, 0x44); }  // Win+D
    }

    // ------------------------------------------------------------------ Controle geral
    class ShellMac
    {
        Config cfg;
        Tema tema;
        readonly List<BarraTopo> barras = new List<BarraTopo>();
        readonly List<DockJanela> docks = new List<DockJanela>();
        IntPtr monitorCheio = IntPtr.Zero;
        DispatcherTimer reiniciarTelas;
        WidgetsJanela widgets;
        MenuApps apps;
        Busca busca;
        DispatcherTimer timerTela, timerRelogio, timerApps, timerBandeja, timerWidgets;
        bool emTelaCheia, limpo, barraWinEscondida, modoSobreposto;
        PapelAnimado papelAnimado;
        int estadoBarraOriginal = -1;
        Native.WinEventProc procEvento;
        IntPtr ganchoEvento;
        uint meuPid;
        public uint MsgTaskbarCreated;
        public IntPtr JanelaAtiva;

        string ArquivoEstado { get { return Path.Combine(Programa.Pasta, "estado_barra.txt"); } }

        public void Iniciar()
        {
            meuPid = (uint)Process.GetCurrentProcess().Id;
            cfg = Config.Carregar();
            tema = Tema.Criar(cfg.Escuro);
            AplicarEstilos();
            MsgTaskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");

            if (cfg.EsconderBarraWindows) EsconderBarraWindows();

            // Uma barra e um dock em cada monitor. Se a barra do Windows (escondida) ainda reserva
            // um espaco no topo de um monitor, a nossa barra ocupa exatamente esse espaco.
            foreach (var tela in Tela.Listar())
            {
                int alturaTopo = barraWinEscondida ? tela.Trabalho.top - tela.Area.top : 0;
                if (alturaTopo < 0 || alturaTopo > 80) alturaTopo = 0;
                var b = new BarraTopo(this, cfg, tema, tela);
                b.Mostrar(alturaTopo);
                barras.Add(b);
                var d = new DockJanela(this, cfg, tema, tela);
                d.Mostrar();
                docks.Add(d);
            }
            modoSobreposto = barras.Any(x => x.Sobreposta);
            CanalPerfilCerto.Iniciar(); // usa o que o PerfilCerto ja mede, quando ele estiver aberto
            if (!string.IsNullOrWhiteSpace(cfg.PapelAnimado))
            {
                try
                {
                    papelAnimado = new PapelAnimado(cfg.PapelAnimado, cfg.PapelAnimadoPausaNaBateria, cfg.PapelAnimadoModo);
                    papelAnimado.Iniciar();
                }
                catch (Exception ex) { Programa.Log("Papel animado: " + ex); papelAnimado = null; }
            }
            if (cfg.Widgets)
            {
                try
                {
                    widgets = new WidgetsJanela(this, tema);
                    widgets.Mostrar();
                }
                catch (Exception ex) { Programa.Log("Widgets: " + ex); widgets = null; }
            }
            busca = new Busca(this, tema);
            busca.Preparar();
            apps = new MenuApps(this, tema);
            var aquecer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(6) };
            aquecer.Tick += (s, e) => { aquecer.Stop(); try { apps.Preaquecer(); } catch (Exception ex) { Programa.Log("Apps: " + ex.Message); } };
            aquecer.Start();
            if (cfg.TeclaWindowsAbreApps)
            {
                teclaWindows = new TeclaWindows(AbrirApps);
                teclaWindows.Iniciar();
            }

            procEvento = new Native.WinEventProc(AoMudarJanela);
            ganchoEvento = Native.SetWinEventHook(3, 3, IntPtr.Zero, procEvento, 0, 0, 0); // EVENT_SYSTEM_FOREGROUND
            if (cfg.EncolherDockMaximizado || cfg.EsconderDockMaximizado)
            {
                procPosicao = new Native.WinEventProc(AoMudarPosicao);
                SeguirJanelaDaFrente(Native.GetForegroundWindow());
            }

            timerTela = CriarTimer(1000, () =>
            {
                VerificarTelas();
                VerificarTelaCheia();
                VerificarMaximizado();
                foreach (var d in docks) if (d.Monitor != monitorCheio) d.GarantirReserva();
                if (barraWinEscondida) ReesconderBarraWindows();
                if (papelAnimado != null) papelAnimado.Atualizar(emTelaCheia ? monitorCheio : IntPtr.Zero);
            });
            timerRelogio = CriarTimer(2000, () => { foreach (var b in barras) if (b.Monitor != monitorCheio) b.AtualizarRelogio(); });
            timerApps = CriarTimer(1500, AtualizarDocks);
            if (widgets != null) timerWidgets = CriarTimer(2000, () => { if (!emTelaCheia) widgets.Atualizar(); });
            timerBandeja = CriarTimer(5000, () => { if (!emTelaCheia) AtualizarBandejaAgora(); });

            AtualizarAppAtivo(Native.GetForegroundWindow());
            foreach (var b in barras) b.AtualizarRelogio();
            AtualizarBandejaAgora();
            assinaturaTelas = AssinaturaTelas();
            Vigia.Iniciar(JanelaUtil.Handle(barras[0].Janela));
        }

        // Dicas (tooltips) e menus no mesmo tema escuro/claro da barra e do dock
        void AplicarEstilos()
        {
            var res = Application.Current.Resources;
            var dica = new Style(typeof(ToolTip));
            dica.Setters.Add(new Setter(Control.BackgroundProperty, tema.FundoMenu));
            dica.Setters.Add(new Setter(Control.ForegroundProperty, tema.Texto));
            dica.Setters.Add(new Setter(Control.BorderBrushProperty, tema.Borda));
            dica.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 4, 8, 4)));
            dica.Setters.Add(new Setter(Control.FontFamilyProperty, Estilo.Fonte));
            dica.Setters.Add(new Setter(Control.FontSizeProperty, 12.0));
            dica.Setters.Add(new Setter(ToolTip.HasDropShadowProperty, false));
            res[typeof(ToolTip)] = dica;

            var menu = new Style(typeof(ContextMenu));
            menu.Setters.Add(new Setter(Control.BackgroundProperty, tema.FundoMenu));
            menu.Setters.Add(new Setter(Control.ForegroundProperty, tema.Texto));
            menu.Setters.Add(new Setter(Control.BorderBrushProperty, tema.Borda));
            menu.Setters.Add(new Setter(Control.FontFamilyProperty, Estilo.Fonte));
            menu.Setters.Add(new Setter(Control.FontSizeProperty, 13.0));
            menu.Setters.Add(new Setter(ContextMenu.HasDropShadowProperty, false));
            // Molde proprio: sem a faixa clara de icones do menu padrao do Windows
            var molde = new ControlTemplate(typeof(ContextMenu));
            var borda = new FrameworkElementFactory(typeof(Border));
            borda.SetValue(Border.BackgroundProperty, tema.FundoMenu);
            borda.SetValue(Border.BorderBrushProperty, tema.Borda);
            borda.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            borda.SetValue(Border.PaddingProperty, new Thickness(5));
            borda.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
            borda.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));
            molde.VisualTree = borda;
            menu.Setters.Add(new Setter(Control.TemplateProperty, molde));
            res[typeof(ContextMenu)] = menu;

            var item = new Style(typeof(MenuItem));
            item.Setters.Add(new Setter(Control.ForegroundProperty, tema.Texto));
            item.Setters.Add(new Setter(Control.TemplateProperty, MoldeItemMenu()));
            res[typeof(MenuItem)] = item;

            var sep = new Style(typeof(Separator));
            var moldeSep = new ControlTemplate(typeof(Separator));
            var linha = new FrameworkElementFactory(typeof(Border));
            linha.SetValue(FrameworkElement.HeightProperty, 1.0);
            linha.SetValue(FrameworkElement.MarginProperty, new Thickness(10, 4, 10, 4));
            linha.SetValue(Border.BackgroundProperty, tema.Borda);
            moldeSep.VisualTree = linha;
            sep.Setters.Add(new Setter(Control.TemplateProperty, moldeSep));
            res[MenuItem.SeparatorStyleKey] = sep;
        }

        // Item de menu no estilo do Mac: destaque azul arredondado, atalho em cinza a direita e submenu
        ControlTemplate MoldeItemMenu()
        {
            var molde = new ControlTemplate(typeof(MenuItem));
            var fundo = new FrameworkElementFactory(typeof(Border), "fundo");
            fundo.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            fundo.SetValue(Border.PaddingProperty, new Thickness(10, 5, 10, 5));
            fundo.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            fundo.SetValue(FrameworkElement.MinWidthProperty, 190.0);

            // DockPanel: icone a esquerda, seta e atalho a direita, titulo no meio
            var grade = new FrameworkElementFactory(typeof(DockPanel));

            var icone = new FrameworkElementFactory(typeof(ContentPresenter));
            icone.SetValue(ContentPresenter.ContentSourceProperty, "Icon");
            icone.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 8, 0));
            icone.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            icone.SetValue(DockPanel.DockProperty, Dock.Left);
            grade.AppendChild(icone);

            var titulo = new FrameworkElementFactory(typeof(ContentPresenter));
            titulo.SetValue(ContentPresenter.ContentSourceProperty, "Header");
            titulo.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
            titulo.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

            var atalho = new FrameworkElementFactory(typeof(TextBlock), "atalho");
            atalho.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("InputGestureText") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            atalho.SetValue(TextBlock.ForegroundProperty, tema.TextoFraco);
            atalho.SetValue(FrameworkElement.MarginProperty, new Thickness(24, 0, 0, 0));
            atalho.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            atalho.SetValue(DockPanel.DockProperty, Dock.Right);

            var seta = new FrameworkElementFactory(typeof(TextBlock), "seta");
            seta.SetValue(TextBlock.TextProperty, "\u203A");
            seta.SetValue(TextBlock.FontSizeProperty, 15.0);
            seta.SetValue(FrameworkElement.MarginProperty, new Thickness(16, -2, 0, 0));
            seta.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
            seta.SetValue(DockPanel.DockProperty, Dock.Right);
            grade.AppendChild(seta);
            grade.AppendChild(atalho);

            var sub = new FrameworkElementFactory(typeof(System.Windows.Controls.Primitives.Popup), "sub");
            sub.SetValue(System.Windows.Controls.Primitives.Popup.PlacementProperty, PlacementMode.Right);
            sub.SetValue(System.Windows.Controls.Primitives.Popup.AllowsTransparencyProperty, true);
            sub.SetBinding(System.Windows.Controls.Primitives.Popup.IsOpenProperty,
                new System.Windows.Data.Binding("IsSubmenuOpen") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            var subBorda = new FrameworkElementFactory(typeof(Border));
            subBorda.SetValue(Border.BackgroundProperty, tema.FundoMenu);
            subBorda.SetValue(Border.BorderBrushProperty, tema.Borda);
            subBorda.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            subBorda.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
            subBorda.SetValue(Border.PaddingProperty, new Thickness(5));
            subBorda.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));
            sub.AppendChild(subBorda);
            sub.SetValue(DockPanel.DockProperty, Dock.Right);
            grade.AppendChild(sub);
            grade.AppendChild(titulo);

            fundo.AppendChild(grade);
            molde.VisualTree = fundo;

            var realce = new Trigger { Property = MenuItem.IsHighlightedProperty, Value = true };
            realce.Setters.Add(new Setter(Border.BackgroundProperty, tema.Selecao, "fundo"));
            realce.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White));
            realce.Setters.Add(new Setter(TextBlock.ForegroundProperty, Brushes.White, "atalho"));
            molde.Triggers.Add(realce);
            var temItens = new Trigger { Property = ItemsControl.HasItemsProperty, Value = true };
            temItens.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "seta"));
            molde.Triggers.Add(temItens);
            var desligado = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            desligado.Setters.Add(new Setter(UIElement.OpacityProperty, 0.4));
            molde.Triggers.Add(desligado);
            return molde;
        }

        static DispatcherTimer CriarTimer(int ms, Action acao)
        {
            var t = new DispatcherTimer(DispatcherPriority.Background);
            t.Interval = TimeSpan.FromMilliseconds(ms);
            t.Tick += (s, e) =>
            {
                try { acao(); } catch (Exception ex) { Programa.Log("Timer: " + ex.Message); }
            };
            t.Start();
            return t;
        }

        public void Limpar()
        {
            if (limpo) return;
            limpo = true;
            try { if (ganchoEvento != IntPtr.Zero) Native.UnhookWinEvent(ganchoEvento); } catch { }
            try { if (ganchoPosicao != IntPtr.Zero) Native.UnhookWinEvent(ganchoPosicao); } catch { }
            foreach (var b in barras) { try { if (b.Barra != null) b.Barra.Remover(); } catch { } }
            foreach (var d in docks)
            {
                try { if (d.Barra != null) d.Barra.Remover(); } catch { }
                try { d.Encerrar(); } catch { }
                try { d.LiberarReserva(); } catch { }
            }
            try { if (busca != null) busca.Desregistrar(); } catch { }
            try { if (widgets != null) widgets.Fechar(); } catch { }
            try { if (papelAnimado != null) papelAnimado.Parar(); } catch { }
            try { if (teclaWindows != null) teclaWindows.Parar(); } catch { }
            try { if (barraWinEscondida || estadoBarraOriginal >= 0) RestaurarBarraWindows(true); } catch { }
            Vigia.MarcarSaidaLimpa();
        }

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

        // ---- janela ativa e tela cheia
        void AoMudarJanela(IntPtr gancho, uint evento, IntPtr hwnd, int obj, int filho, uint thread, uint tempo)
        {
            try
            {
                SeguirJanelaDaFrente(hwnd);
                AtualizarAppAtivo(hwnd);
                VerificarTelaCheia();
                VerificarMaximizado();
                AtualizarDocks();
            }
            catch (Exception ex) { Programa.Log("Evento: " + ex.Message); }
        }

        void AtualizarAppAtivo(IntPtr h)
        {
            if (h == IntPtr.Zero) return;
            uint pid;
            Native.GetWindowThreadProcessId(h, out pid);
            if (pid == meuPid) return;
            string classe = Native.Classe(h);
            if (classe == "Progman" || classe == "WorkerW")
            {
                JanelaAtiva = IntPtr.Zero;
                foreach (var b in barras) b.DefinirApp("Área de Trabalho");
                return;
            }
            if (classe == "Shell_TrayWnd" || classe == "Shell_SecondaryTrayWnd" ||
                classe == "Windows.UI.Core.CoreWindow" || classe == "XamlExplorerHostIslandWindow" ||
                classe == "TopLevelWindowForOverflowXamlIsland" || classe == "NotifyIconOverflowWindow")
                return;
            JanelaAtiva = h;
            string nomeApp = NomeApp(h, pid);
            foreach (var b in barras) b.DefinirApp(nomeApp);
        }

        string NomeApp(IntPtr h, uint pid)
        {
            string caminho = Native.CaminhoProcesso(pid);
            if (caminho == null) return Native.Titulo(h);
            string arq = Path.GetFileName(caminho);
            if (arq.Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
            {
                string t = Native.Titulo(h);
                return t.Length > 0 ? t : "App";
            }
            return Janelas.NomeDoExe(caminho);
        }

        Native.WinEventProc procPosicao;
        IntPtr ganchoPosicao;
        uint threadSeguida;

        // Os docks usam a mesma lista de janelas (antes cada monitor fazia a sua)
        void AtualizarDocks()
        {
            var janelas = Janelas.Listar(meuPid);
            foreach (var d in docks) if (d.Monitor != monitorCheio) d.AtualizarIndicadores(janelas);
        }

        // Avisos de "a janela mudou de lugar ou de tamanho" so do programa da frente.
        // Ouvir o sistema inteiro faria o MacShell acordar a cada movimento do mouse.
        void SeguirJanelaDaFrente(IntPtr h)
        {
            if (procPosicao == null || h == IntPtr.Zero) return;
            uint pid;
            uint tid = Native.GetWindowThreadProcessId(h, out pid);
            if (tid == 0 || pid == meuPid || tid == threadSeguida) return;
            if (ganchoPosicao != IntPtr.Zero) Native.UnhookWinEvent(ganchoPosicao);
            ganchoPosicao = Native.SetWinEventHook(0x800B, 0x800B, IntPtr.Zero, procPosicao, pid, tid, 0); // EVENT_OBJECT_LOCATIONCHANGE
            threadSeguida = ganchoPosicao != IntPtr.Zero ? tid : 0;
        }

        // A janela da frente esta maximizada no monitor principal?
        void VerificarMaximizado()
        {
            if (docks.Count == 0 || !(cfg.EncolherDockMaximizado || cfg.EsconderDockMaximizado)) return;
            IntPtr h = Native.GetForegroundWindow();
            if (h == IntPtr.Zero) return;
            uint pid;
            Native.GetWindowThreadProcessId(h, out pid);
            if (pid == meuPid) return; // menus e janelas do MacShell nao mudam o estado
            string c = Native.Classe(h);
            bool max = c != "Progman" && c != "WorkerW" && c != "Shell_TrayWnd" && Native.IsZoomed(h);
            // Muda so o dock do monitor onde esta a janela da frente
            IntPtr mon = Native.MonitorFromWindow(h, 2);
            foreach (var d in docks) if (d.Monitor == mon) d.Compactar(max);
        }

        void AoMudarPosicao(IntPtr gancho, uint evento, IntPtr hwnd, int obj, int filho, uint thread, uint tempo)
        {
            // So interessa a janela da frente (maximizar e restaurar mudam a posicao dela)
            if (obj != 0 || hwnd != Native.GetForegroundWindow()) return;
            try { VerificarMaximizado(); } catch { }
        }

        void VerificarTelaCheia()
        {
            IntPtr h = Native.GetForegroundWindow();
            bool cheia = false;
            IntPtr monCheio = IntPtr.Zero;
            if (h != IntPtr.Zero)
            {
                uint pid;
                Native.GetWindowThreadProcessId(h, out pid);
                if (pid == meuPid) return; // nossas janelas nao mudam o estado
                string c = Native.Classe(h);
                if (c != "Progman" && c != "WorkerW" && c != "Shell_TrayWnd")
                {
                    Native.RECT r;
                    if (Native.GetWindowRect(h, out r))
                    {
                        IntPtr mon = Native.MonitorFromWindow(h, 2);
                        var mi = new Native.MONITORINFO();
                        mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO));
                        if (Native.GetMonitorInfo(mon, ref mi))
                        {
                            cheia = r.left <= mi.rcMonitor.left && r.top <= mi.rcMonitor.top &&
                                    r.right >= mi.rcMonitor.right && r.bottom >= mi.rcMonitor.bottom;
                            if (cheia) monCheio = mon;
                        }
                    }
                }
            }
            // Esconde a barra e o dock so do monitor onde o jogo ou video esta em tela cheia
            if (monCheio != monitorCheio)
            {
                monitorCheio = monCheio;
                emTelaCheia = cheia;
                foreach (var b in barras) b.Visivel(b.Monitor != monCheio && (!b.Sobreposta || barraWinEscondida));
                foreach (var d in docks) d.Visivel(d.Monitor != monCheio);
                if (widgets != null) widgets.Visivel(!cheia);
            }
        }

        // ---- acoes usadas pelas janelas
        public void AbrirBusca() { busca.Alternar(); }

        public void AbrirApps() { if (apps != null) apps.Alternar(Native.MonitorDoMouse()); }

        public void MenuSistema(UIElement alvo)
        {
            var cm = new ContextMenu();
            cm.Items.Add(Mi("Sobre este PC", () => Abrir.Url("ms-settings:about")));
            cm.Items.Add(new Separator());
            cm.Items.Add(Mi("Aplicativos", AbrirApps, cfg.TeclaWindowsAbreApps ? "Win" : null));
            cm.Items.Add(Mi("Configurações do Windows", () => Abrir.Url("ms-settings:"), "Win+I"));
            cm.Items.Add(Mi("Menu Iniciar do Windows", Teclas.Iniciar, "Ctrl+Esc"));
            cm.Items.Add(new Separator());
            cm.Items.Add(Mi("Suspender", Energia.Suspender));
            cm.Items.Add(Mi("Reiniciar...", () => Confirmacao.Perguntar(tema,
                "Tem certeza de que deseja reiniciar o computador agora?", "Reiniciando", "Reiniciar", Energia.Reiniciar)));
            cm.Items.Add(Mi("Desligar...", () => Confirmacao.Perguntar(tema,
                "Tem certeza de que deseja desligar o computador agora?", "Desligando", "Desligar", Energia.Desligar)));
            cm.Items.Add(new Separator());
            cm.Items.Add(Mi("Bloquear tela", Energia.Bloquear, "Win+L"));
            cm.Items.Add(Mi("Encerrar sessão...", () => Confirmacao.Perguntar(tema,
                "Tem certeza de que deseja encerrar a sessão agora?", "Encerrando a sessão", "Encerrar sessão", Energia.Sair)));
            cm.PlacementTarget = alvo;
            cm.Placement = PlacementMode.Bottom;
            cm.IsOpen = true;
        }

        // ---- tecla Windows sozinha abre o menu de apps (atalhos como Win+E continuam normais)
        TeclaWindows teclaWindows;

        public void AtualizarBandejaAgora()
        {
            var lista = Janelas.SegundoPlano(meuPid);
            foreach (var b in barras) b.AtualizarBandeja(lista);
        }

        // Posicao, tamanho e escala de cada monitor. Se mudar (inclusive so a escala, que o Windows
        // nao avisa como troca de monitor), o MacShell recomeca com a disposicao nova.
        string assinaturaTelas;

        static string AssinaturaTelas()
        {
            var partes = new List<string>();
            foreach (var t in Tela.Listar())
            {
                uint dx = 0, dy;
                try { Native.GetDpiForMonitor(t.H, 0, out dx, out dy); } catch { }
                partes.Add(string.Format("{0},{1},{2},{3}@{4}{5}", t.Area.left, t.Area.top, t.Area.right, t.Area.bottom, dx, t.Principal ? "*" : ""));
            }
            return string.Join(";", partes);
        }

        void VerificarTelas()
        {
            if (assinaturaTelas == null) return;
            string agora = AssinaturaTelas();
            if (agora == assinaturaTelas) return;
            assinaturaTelas = agora;
            Programa.Log("Monitores mudaram: " + agora);
            AoMudarTelas();
        }

        // Monitor ligado ou desligado: espera assentar e recomeca com a nova disposicao
        public void AoMudarTelas()
        {
            if (reiniciarTelas == null)
            {
                reiniciarTelas = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                reiniciarTelas.Tick += (s, e) => { reiniciarTelas.Stop(); Reiniciar(); };
            }
            reiniciarTelas.Stop();
            reiniciarTelas.Start();
        }

        public void RecarregarDock()
        {
            foreach (var d in docks) d.Construir();
            AtualizarDocks();
        }

        public void Reiniciar()
        {
            try
            {
                Process.Start(new ProcessStartInfo(Programa.Exe, Programa.Modo + " --esperar") { UseShellExecute = false });
            }
            catch (Exception ex) { Programa.Log("Reiniciar: " + ex.Message); }
            Application.Current.Shutdown();
        }

        public static MenuItem Mi(string texto, Action acao, string atalho = null)
        {
            var m = new MenuItem { Header = texto };
            if (atalho != null) m.InputGestureText = atalho;
            m.Click += (s, e) =>
            {
                try { acao(); } catch (Exception ex) { Programa.Log("Menu: " + ex.Message); }
            };
            return m;
        }

        public void AdicionarMenuGeral(ContextMenu cm)
        {
            cm.Items.Add(Mi("Editar apps do Dock...", () => Abrir.Notepad(DockArquivo.Arquivo)));
            cm.Items.Add(Mi("Configurações do MacShell...", () => Abrir.Notepad(Config.Arquivo)));
            cm.Items.Add(Mi(barraWinEscondida ? "Mostrar barra de tarefas do Windows" : "Esconder barra de tarefas do Windows", AlternarBarraWindows));
            if (File.Exists(Janelas.ArquivoOcultos))
                cm.Items.Add(Mi("Mostrar ícones escondidos da barra", () => { Janelas.MostrarOcultos(); AtualizarBandejaAgora(); }));
            cm.Items.Add(Mi("Recarregar", Reiniciar));
            cm.Items.Add(new Separator());
            cm.Items.Add(Mi("Sair do MacShell", () => Application.Current.Shutdown()));
        }

        // As opcoes do MacShell num submenu, para o menu de cada app ficar curto
        public MenuItem SubmenuGeral()
        {
            var sub = new MenuItem { Header = "Opções do MacShell" };
            var temp = new ContextMenu();
            AdicionarMenuGeral(temp);
            var lista = temp.Items.Cast<object>().ToList();
            temp.Items.Clear();
            foreach (var i in lista) sub.Items.Add(i);
            return sub;
        }

        public void MenuGeral(UIElement alvo)
        {
            var cm = new ContextMenu();
            AdicionarMenuGeral(cm);
            cm.PlacementTarget = alvo;
            cm.Placement = PlacementMode.MousePoint;
            cm.IsOpen = true;
        }

        public void MenuApp(UIElement alvo)
        {
            IntPtr h = JanelaAtiva;
            var cm = new ContextMenu();
            if (h != IntPtr.Zero && Native.IsWindow(h))
            {
                bool max = Native.IsZoomed(h);
                cm.Items.Add(Mi("Minimizar", () => Native.PostMessage(h, 0x112, (IntPtr)0xF020, IntPtr.Zero)));
                cm.Items.Add(Mi(max ? "Restaurar tamanho" : "Maximizar",
                    () => Native.PostMessage(h, 0x112, (IntPtr)(max ? 0xF120 : 0xF030), IntPtr.Zero)));
                cm.Items.Add(Mi("Fechar janela", () => Native.PostMessage(h, 0x112, (IntPtr)0xF060, IntPtr.Zero)));
                cm.Items.Add(new Separator());
            }
            cm.Items.Add(Mi("Mostrar todas as janelas", Teclas.TodasJanelas));
            cm.Items.Add(Mi("Mostrar a área de trabalho", Teclas.AreaDeTrabalho));
            cm.PlacementTarget = alvo;
            cm.Placement = PlacementMode.Bottom;
            cm.IsOpen = true;
        }
    }

    // ------------------------------------------------------------------ Tecla Windows
    // Fica numa thread so dela: se a tela do MacShell estiver ocupada, o Windows nao desliga o atalho.
    // Soltar a tecla Windows sozinha abre o menu de apps; com outra tecla ou um clique no meio, nao.
    class TeclaWindows
    {
        readonly Action aoTocar;
        readonly Dispatcher tela;
        Native.LowLevelProc procTeclado, procMouse;
        IntPtr ganchoTeclado, ganchoMouse;
        uint idThread;
        bool winPressionado, outraAcao;
        uint ultimoWin;

        public TeclaWindows(Action aoTocar)
        {
            this.aoTocar = aoTocar;
            tela = Dispatcher.CurrentDispatcher;
        }

        public void Iniciar()
        {
            var t = new Thread(Laco) { IsBackground = true, Name = "Tecla Windows", Priority = ThreadPriority.AboveNormal };
            t.Start();
        }

        public void Parar()
        {
            if (idThread != 0) Native.PostThreadMessage(idThread, 0x0012, IntPtr.Zero, IntPtr.Zero); // WM_QUIT
        }

        void Laco()
        {
            idThread = Native.GetCurrentThreadId();
            procTeclado = AoTeclar;
            procMouse = AoMouse;
            ganchoTeclado = Native.SetWindowsHookEx(13, procTeclado, Native.GetModuleHandle(null), 0); // WH_KEYBOARD_LL
            if (ganchoTeclado == IntPtr.Zero) { Programa.Log("Nao deu para capturar a tecla Windows"); return; }
            Native.MSG m;
            while (Native.GetMessage(out m, IntPtr.Zero, 0, 0) > 0) { }
            SoltarMouse();
            Native.UnhookWindowsHookEx(ganchoTeclado);
        }

        // O mouse so e observado enquanto a tecla Windows esta apertada
        void OuvirMouse()
        {
            if (ganchoMouse == IntPtr.Zero)
                ganchoMouse = Native.SetWindowsHookEx(14, procMouse, Native.GetModuleHandle(null), 0); // WH_MOUSE_LL
        }

        void SoltarMouse()
        {
            if (ganchoMouse == IntPtr.Zero) return;
            Native.UnhookWindowsHookEx(ganchoMouse);
            ganchoMouse = IntPtr.Zero;
        }

        IntPtr AoMouse(int codigo, IntPtr w, IntPtr l)
        {
            if (codigo >= 0)
            {
                int msg = w.ToInt32();
                // botoes esquerdo, direito, do meio, laterais e rodinha
                if (msg == 0x201 || msg == 0x204 || msg == 0x207 || msg == 0x20B || msg == 0x20A || msg == 0x20E) outraAcao = true;
            }
            return Native.CallNextHookEx(ganchoMouse, codigo, w, l);
        }

        IntPtr AoTeclar(int codigo, IntPtr w, IntPtr l)
        {
            try
            {
                if (codigo >= 0)
                {
                    var k = (Native.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(l, typeof(Native.KBDLLHOOKSTRUCT));
                    if ((k.flags & 0x10) == 0) // ignora teclas simuladas (inclusive as do proprio MacShell)
                    {
                        int msg = w.ToInt32();
                        bool desce = msg == 0x100 || msg == 0x104;
                        bool sobe = msg == 0x101 || msg == 0x105;
                        bool ehWin = k.vkCode == 0x5B || k.vkCode == 0x5C;
                        if (ehWin)
                        {
                            // Segurar a tecla repete o "desce"; um intervalo grande indica que o "sobe"
                            // se perdeu (por exemplo no Win+L) e que esta e uma nova pressao
                            bool nova = !winPressionado || k.time - ultimoWin > 1000;
                            if (desce)
                            {
                                if (nova) { winPressionado = true; outraAcao = false; OuvirMouse(); }
                                ultimoWin = k.time;
                            }
                            else if (sobe && winPressionado)
                            {
                                winPressionado = false;
                                SoltarMouse();
                                if (!outraAcao)
                                {
                                    // Uma tecla "neutra" antes de soltar impede o Iniciar de abrir
                                    Native.keybd_event(0xE8, 0, 0, UIntPtr.Zero);
                                    Native.keybd_event(0xE8, 0, 2, UIntPtr.Zero);
                                    tela.BeginInvoke(aoTocar);
                                }
                            }
                        }
                        else if (desce && winPressionado) outraAcao = true;
                    }
                }
            }
            catch { }
            return Native.CallNextHookEx(ganchoTeclado, codigo, w, l);
        }
    }

    // ------------------------------------------------------------------ Barra superior
    class BarraTopo
    {
        const double Altura = 28;
        readonly ShellMac shell;
        readonly Config cfg;
        readonly Tema tema;
        public Window Janela;
        public AppBar Barra;
        public IntPtr Monitor;
        public bool Sobreposta;
        readonly bool principal;
        readonly Native.RECT area;
        TextBlock txtApp, txtRelogio, txtBateria, txtBateriaIcone;
        Border itemBateria;
        StackPanel painelBandeja;
        string ultimoRelogio = "", assinaturaBandeja = null, ultimaDicaBateria = "Bateria";

        public BarraTopo(ShellMac shell, Config cfg, Tema tema, Tela tela)
        {
            area = tela.Area;
            Monitor = tela.H;
            principal = tela.Principal;
            this.shell = shell;
            this.cfg = cfg;
            this.tema = tema;
            Janela = JanelaUtil.Nova("MacShell Barra", tema.FundoBarra);

            var grade = new Grid();
            grade.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grade.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grade.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var esq = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 0, 0) };
            // Como o menu da maca do Mac: apps, ajustes e energia
            Border botaoIniciar = null;
            botaoIniciar = Item(LogoOuSimbolo(), () => shell.MenuSistema(botaoIniciar));
            botaoIniciar.MouseRightButtonUp += (s, e) => { e.Handled = true; shell.MenuSistema(botaoIniciar); };
            esq.Children.Add(botaoIniciar);
            txtApp = Texto("", true, Estilo.Fonte, 13);
            txtApp.MaxWidth = 320;
            txtApp.TextTrimming = TextTrimming.CharacterEllipsis;
            Border itemApp = null;
            itemApp = Item(txtApp, () => shell.MenuApp(itemApp));
            esq.Children.Add(itemApp);
            Grid.SetColumn(esq, 0);
            grade.Children.Add(esq);

            var dir = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 6, 0) };
            // A barra de tarefas do Windows pode ser mostrada pelo botao direito > "Mostrar barra de tarefas do Windows"
            painelBandeja = new StackPanel { Orientation = Orientation.Horizontal };
            dir.Children.Add(painelBandeja);
            txtBateria = Texto("", false, Estilo.Fonte, 13);
            txtBateriaIcone = Texto("", false, Estilo.FonteIcones, 15);
            txtBateriaIcone.Margin = new Thickness(0, 1, 6, 0);
            var bateriaConteudo = new StackPanel { Orientation = Orientation.Horizontal };
            bateriaConteudo.Children.Add(txtBateriaIcone);
            bateriaConteudo.Children.Add(txtBateria);
            itemBateria = Item(bateriaConteudo, () => Abrir.Url("ms-settings:batterysaver"));
            itemBateria.ToolTip = "Bateria";
            itemBateria.Visibility = Visibility.Collapsed;
            dir.Children.Add(itemBateria);
            var lupa = Item(Texto("\uE721", false, Estilo.FonteIcones, 13), shell.AbrirBusca);
            lupa.ToolTip = "Buscar (Alt+Espaço)";
            dir.Children.Add(lupa);
            var rapidas = Item(Texto("\uE713", false, Estilo.FonteIcones, 13), Teclas.ConfigRapidas);
            rapidas.ToolTip = "Wi-Fi, som e brilho";
            dir.Children.Add(rapidas);
            txtRelogio = Texto("", false, Estilo.Fonte, 13);
            var relogio = Item(txtRelogio, Teclas.Notificacoes);
            relogio.ToolTip = "Notificações e calendário";
            dir.Children.Add(relogio);
            Grid.SetColumn(dir, 2);
            grade.Children.Add(dir);

            grade.Background = Brushes.Transparent;
            grade.MouseRightButtonUp += (s, e) => { e.Handled = true; shell.MenuGeral(grade); };
            Janela.Content = grade;
        }

        // Logo personalizado: um arquivo logo.png (ou .ico/.jpg) na pasta do MacShell substitui o ⌘.
        // Por padrao vira um icone de uma cor so, como o logo da barra do Mac.
        UIElement LogoOuSimbolo()
        {
            foreach (var nome in new[] { "logo.png", "logo.ico", "logo.jpg" })
            {
                string arq = Path.Combine(Programa.Pasta, nome);
                if (!File.Exists(arq)) continue;
                try
                {
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.UriSource = new Uri(arq);
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.DecodePixelHeight = 64;
                    bi.EndInit();
                    bi.Freeze();
                    double alt = 17, larg = Math.Min(34, alt * bi.PixelWidth / Math.Max(1, bi.PixelHeight));
                    if (cfg.LogoMonocromatico)
                    {
                        var mascara = new ImageBrush(bi) { Stretch = Stretch.Uniform };
                        mascara.Freeze();
                        return new System.Windows.Shapes.Rectangle
                        {
                            Width = larg, Height = alt, Fill = tema.Texto, OpacityMask = mascara,
                            VerticalAlignment = VerticalAlignment.Center
                        };
                    }
                    var img = new Image { Source = bi, Width = larg, Height = alt, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    return img;
                }
                catch (Exception ex) { Programa.Log("Logo: " + ex.Message); }
            }
            return Texto("\u2318", true, Estilo.Fonte, 15);
        }

        TextBlock Texto(string t, bool negrito, FontFamily fonte, double tamanho)
        {
            var tb = new TextBlock
            {
                Text = t,
                Foreground = tema.Texto,
                FontFamily = fonte,
                FontSize = tamanho,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (negrito) tb.FontWeight = FontWeights.SemiBold;
            return tb;
        }

        Border Item(UIElement conteudo, Action clique)
        {
            var b = new Border
            {
                Child = conteudo,
                Padding = new Thickness(9, 0, 9, 0),
                Margin = new Thickness(1, 3, 1, 3),
                CornerRadius = new CornerRadius(5),
                Background = Brushes.Transparent
            };
            b.MouseEnter += (s, e) => b.Background = tema.Destaque;
            b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; clique(); };
            return b;
        }

        public void Mostrar(int alturaSobrepostaPx)
        {
            JanelaUtil.SemAtivacao(Janela);
            HwndSource.FromHwnd(JanelaUtil.Handle(Janela)).AddHook(WndProc);
            double fatorTela = Native.FatorDoMonitor(Monitor, JanelaUtil.Escala(Janela));
            var conteudoBarra = Janela.Content as FrameworkElement;
            if (conteudoBarra != null && Math.Abs(fatorTela - 1) > 0.01) conteudoBarra.LayoutTransform = new ScaleTransform(fatorTela, fatorTela);
            if (alturaSobrepostaPx > 0)
            {
                // Ocupa o espaco que o Windows ja reserva para a propria barra (no topo)
                double esc = JanelaUtil.Escala(Janela);
                Sobreposta = true;
                int alt = Math.Max(alturaSobrepostaPx, (int)(24 * esc));
                Native.SetWindowPos(JanelaUtil.Handle(Janela), IntPtr.Zero, area.left, area.top, area.right - area.left, alt, 0x0004 | 0x0010);
            }
            else
            {
                Barra = new AppBar(Janela, AppBar.TOPO, Math.Ceiling(Altura * fatorTela), 0, "Topo", area);
                Barra.Registrar();
            }
            Janela.Show();
        }

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (Barra != null && msg == (int)Barra.MsgCallback)
            {
                if (wParam.ToInt64() == 1) Barra.Posicionar(); // ABN_POSCHANGED
            }
            else if (!principal) { }   // os avisos abaixo chegam a todas as barras; uma basta
            else if (shell.MsgTaskbarCreated != 0 && msg == (int)shell.MsgTaskbarCreated)
            {
                shell.AoReiniciarExplorer();
            }
            else if (msg == 0x007E) // WM_DISPLAYCHANGE: monitor ligado, desligado ou trocado
            {
                shell.AoMudarTelas();
            }
            return IntPtr.Zero;
        }

        public void Visivel(bool v)
        {
            if (v) Janela.Show(); else Janela.Hide();
        }

        public void DefinirApp(string nome) { txtApp.Text = nome; }

        public void AtualizarBandeja(List<string> caminhos)
        {
            string assinatura = string.Join("|", caminhos);
            if (assinatura == assinaturaBandeja) return;
            assinaturaBandeja = assinatura;
            painelBandeja.Children.Clear();
            int max = cfg.MaxIconesBarra;
            var visiveis = caminhos.Take(max).ToList();
            var extras = caminhos.Skip(max).ToList();
            foreach (var c in visiveis) painelBandeja.Children.Add(CriarIconeBandeja(c));
            if (extras.Count > 0)
            {
                var txt = Texto("+" + extras.Count, false, Estilo.Fonte, 12);
                txt.Foreground = tema.TextoFraco;
                Border mais = null;
                mais = Item(txt, () => MenuExtras(extras, mais));
                mais.Padding = new Thickness(6, 0, 6, 0);
                mais.ToolTip = "Outros programas em segundo plano";
                painelBandeja.Children.Add(mais);
            }
        }

        UIElement IconeImagem(string caminho, string nome, double tamanho, out Image imagem)
        {
            imagem = null;
            var img = Icones.Obter(caminho, 32);
            if (img == null) return Icones.Letra(nome, tamanho);
            imagem = new Image
            {
                Source = cfg.IconesColoridos ? img : Icones.Cinza(img),
                Width = tamanho,
                Height = tamanho,
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(imagem, BitmapScalingMode.HighQuality);
            return imagem;
        }

        UIElement CriarIconeBandeja(string caminho)
        {
            string nome = Janelas.NomeDoExe(caminho);
            Image im;
            var icone = IconeImagem(caminho, nome, 16, out im);
            Border item = null;
            item = Item(icone, () => Abrir.Executar(caminho));
            item.Padding = new Thickness(6, 0, 6, 0);
            item.ToolTip = nome;
            if (im != null && !cfg.IconesColoridos)
            {
                // Mostra a cor original ao passar o mouse
                var cinza = im.Source;
                var cor = Icones.Obter(caminho, 32);
                item.MouseEnter += (s, e) => im.Source = cor;
                item.MouseLeave += (s, e) => im.Source = cinza;
            }
            item.MouseRightButtonUp += (s, e) =>
            {
                e.Handled = true;
                var cm = new ContextMenu();
                AdicionarAcoesBandeja(cm, nome, caminho);
                cm.Items.Add(new Separator());
                cm.Items.Add(ShellMac.Mi("Mostrar todos os ícones da bandeja do Windows", shell.AlternarBarraWindows));
                cm.PlacementTarget = item;
                cm.Placement = PlacementMode.Bottom;
                cm.IsOpen = true;
            };
            return item;
        }

        void AdicionarAcoesBandeja(ItemsControl menu, string nome, string caminho)
        {
            menu.Items.Add(ShellMac.Mi("Abrir " + nome, () => Abrir.Executar(caminho)));
            menu.Items.Add(ShellMac.Mi("Esconder da barra", () => { Janelas.Ocultar(nome); assinaturaBandeja = null; shell.AtualizarBandejaAgora(); }));
            // O PerfilCerto sai pelo proprio menu: encerrar o processo pularia a volta das configuracoes da placa
            if (caminho == null || caminho.IndexOf("perfilcerto", StringComparison.OrdinalIgnoreCase) < 0)
                menu.Items.Add(ShellMac.Mi("Encerrar " + nome, () => Encerrar(caminho)));
        }

        void MenuExtras(List<string> extras, UIElement alvo)
        {
            var cm = new ContextMenu();
            foreach (var c in extras)
            {
                string caminho = c;
                string nome = Janelas.NomeDoExe(caminho);
                Image im;
                var icone = IconeImagem(caminho, nome, 16, out im);
                var sub = new MenuItem { Header = nome, Icon = icone };
                AdicionarAcoesBandeja(sub, nome, caminho);
                cm.Items.Add(sub);
            }
            cm.Items.Add(new Separator());
            cm.Items.Add(ShellMac.Mi("Mostrar todos os ícones da bandeja do Windows", shell.AlternarBarraWindows));
            cm.PlacementTarget = alvo;
            cm.Placement = PlacementMode.Bottom;
            cm.IsOpen = true;
        }

        static void Encerrar(string caminho)
        {
            string nome = Path.GetFileNameWithoutExtension(caminho);
            foreach (var p in Process.GetProcessesByName(nome))
            {
                try
                {
                    string cam = Native.CaminhoProcesso((uint)p.Id);
                    if (cam != null && cam.Equals(caminho, StringComparison.OrdinalIgnoreCase)) p.Kill();
                }
                catch { }
                finally { p.Dispose(); }
            }
        }

        public void AtualizarRelogio()
        {
            string s = DateTime.Now.ToString("ddd d 'de' MMM  HH:mm", Estilo.PtBr).Replace(".", "");
            if (s.Length > 0) s = char.ToUpper(s[0]) + s.Substring(1);
            if (s != ultimoRelogio) { txtRelogio.Text = s; ultimoRelogio = s; }

            if (!cfg.MostrarBateria) return;
            Native.SYSTEM_POWER_STATUS ps;
            if (Native.GetSystemPowerStatus(out ps) && ps.BatteryFlag != 128 && ps.BatteryLifePercent <= 100)
            {
                itemBateria.Visibility = Visibility.Visible;
                int nivel = (int)Math.Round(ps.BatteryLifePercent / 10.0);
                bool carregando = ps.ACLineStatus == 1;
                // Segoe Fluent/MDL2: Battery0..10 = EBA0..EBAA, BatteryCharging0..10 = EBAB..EBB5
                txtBateriaIcone.Text = ((char)((carregando ? 0xEBAB : 0xEBA0) + nivel)).ToString();
                txtBateria.Text = ps.BatteryLifePercent + "%";
                var pc = CanalPerfilCerto.Atual;
                string dica = "Bateria";
                if (pc != null && pc.PerfilNome != null) dica += "\nPerfil: " + pc.PerfilNome;
                if (pc != null && pc.LimiteCarga.HasValue) dica += "\nLimite de carga: " + pc.LimiteCarga.Value.ToString("0") + "%";
                if (dica != ultimaDicaBateria) { itemBateria.ToolTip = dica; ultimaDicaBateria = dica; }
            }
            else itemBateria.Visibility = Visibility.Collapsed;
        }
    }

    // ------------------------------------------------------------------ Janelas abertas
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
                    int oculta;
                    if (Native.DwmGetWindowAttribute(h, 14, out oculta, 4) == 0 && oculta != 0) return true; // DWMWA_CLOAKED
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
                        string real = CaminhoUwp(h, pid);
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

        public static string CaminhoDaJanela(IntPtr h)
        {
            if (h == IntPtr.Zero) return null;
            uint pid;
            Native.GetWindowThreadProcessId(h, out pid);
            string cam = Native.CaminhoProcesso(pid);
            if (cam != null && Path.GetFileName(cam).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
            {
                string real = CaminhoUwp(h, pid);
                if (real != null) cam = real;
            }
            return cam;
        }

        static string CaminhoUwp(IntPtr h, uint pidMoldura)
        {
            string achado = null;
            Native.EnumChildWindows(h, (f, p) =>
            {
                uint pid;
                Native.GetWindowThreadProcessId(f, out pid);
                if (pid != pidMoldura)
                {
                    achado = Native.CaminhoProcesso(pid);
                    if (achado != null) return false;
                }
                return true;
            }, IntPtr.Zero);
            return achado;
        }

        // Diz se um app fixado no dock (caminho do dock.txt) e o mesmo programa de uma janela aberta
        public static bool Corresponde(string fixo, string exe)
        {
            if (string.IsNullOrEmpty(fixo) || string.IsNullOrEmpty(exe)) return false;
            if (fixo.Equals(exe, StringComparison.OrdinalIgnoreCase)) return true;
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
        public static List<string> SegundoPlano(uint meuPid)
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
                if (pid == meuPid || pid == 0) continue;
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
            if (hs.Count == 1 && i == 0)
            {
                Native.ShowWindow(hs[0], 6); // SW_MINIMIZE
                return;
            }
            IntPtr alvo = hs[(i + 1) % hs.Count];
            if (Native.IsIconic(alvo)) Native.ShowWindow(alvo, 9); // SW_RESTORE
            Native.SetForegroundWindow(alvo);
        }
    }

    // ------------------------------------------------------------------ Dock
    class DockJanela
    {
        // Um icone do dock: fixado (Caminho do dock.txt) ou aberto (Chave da janela)
        class ItemVisual
        {
            public Border Ponto;
            public string Caminho;
            public string Chave;
            public bool Fixado;
            public TranslateTransform Salto;
            public ScaleTransform Escala;
        }

        readonly ShellMac shell;
        readonly Config cfg;
        readonly Tema tema;
        public Window Janela;
        public AppBar Barra;
        public IntPtr Monitor;
        readonly Native.RECT area;
        readonly StackPanel painel;
        readonly StackPanel painelAbertos = new StackPanel { Orientation = Orientation.Horizontal };
        readonly List<ItemVisual> itens = new List<ItemVisual>();      // fixados
        readonly List<ItemVisual> abertos = new List<ItemVisual>();    // abertos nao fixados
        readonly List<string> ordemAbertos = new List<string>();
        readonly HashSet<string> atencao = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<ItemDock> fixados = new List<ItemDock>();
        string assinaturaAbertos = null;
        readonly double tam, folga, alturaReservada;
        readonly uint meuPid = (uint)Process.GetCurrentProcess().Id;
        uint msgShellHook;
        DispatcherTimer atualizarEmBreve;
        readonly ScaleTransform encolher = new ScaleTransform(1, 1);
        bool compacto;
        double fatorTela = 1.0;
        readonly TranslateTransform deslize = new TranslateTransform(0, 0);
        bool escondido;      // janela maximizada: dock fora da tela e sem reservar espaco
        bool espiando;       // escondido, mas mostrado porque o mouse encostou embaixo
        DispatcherTimer vigiaMouse;
        DateTime saiuEm = DateTime.MinValue;
        bool monitorAbaixo;  // outro monitor encostado embaixo: o mouse passa direto para ele
        static readonly SolidColorBrush Laranja = Pinta(Color.FromRgb(0xFF, 0x9F, 0x0A));

        static SolidColorBrush Pinta(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        public DockJanela(ShellMac shell, Config cfg, Tema tema, Tela tela)
        {
            area = tela.Area;
            Monitor = tela.H;
            this.shell = shell;
            this.cfg = cfg;
            this.tema = tema;
            tam = cfg.TamanhoIcone;
            folga = Math.Ceiling(tam * 0.45) + 6;   // espaco acima para o icone crescer e pular
            alturaReservada = tam + 22;

            Janela = JanelaUtil.Nova("MacShell Dock", Brushes.Transparent);
            var raiz = new Grid();
            painel = new StackPanel { Orientation = Orientation.Horizontal };
            var fundo = new Border
            {
                CornerRadius = new CornerRadius(Math.Round(tam * 0.36)),
                Background = tema.FundoDock,
                BorderBrush = tema.Borda,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(4, 4, 4, 1),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 4),
                Child = painel
            };
            fundo.MouseRightButtonUp += (s, e) => { e.Handled = true; shell.MenuGeral(fundo); };
            fundo.LayoutTransform = encolher;
            fundo.RenderTransform = deslize;
            raiz.Children.Add(fundo);
            Janela.Content = raiz;

            atualizarEmBreve = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            atualizarEmBreve.Tick += (s, e) => { atualizarEmBreve.Stop(); AtualizarIndicadores(); };
            Construir();
        }

        Border Separador()
        {
            return new Border { Width = 1, Margin = new Thickness(5, 8, 5, 10), Background = tema.Divisor };
        }

        // Apps fixados, depois os abertos (antes do ultimo separador, onde fica a Lixeira)
        public void Construir()
        {
            painel.Children.Clear();
            itens.Clear();
            fixados = DockArquivo.Carregar();
            painel.Children.Add(CriarBotaoApps());
            int ultimoSep = fixados.FindLastIndex(x => x.Separador);
            for (int k = 0; k < fixados.Count; k++)
            {
                if (k == ultimoSep) painel.Children.Add(painelAbertos);
                var it = fixados[k];
                if (it.Separador) { painel.Children.Add(Separador()); continue; }
                painel.Children.Add(CriarFixado(it));
            }
            if (ultimoSep < 0) painel.Children.Add(painelAbertos);
            assinaturaAbertos = null;
        }

        Grid CriarBotao(string dica, string nome, string caminhoIcone, out ItemVisual visual, UIElement iconeProprio = null)
        {
            var grade = new Grid { Width = tam + 4, Height = tam + 7, Background = Brushes.Transparent };
            var img = caminhoIcone != null && iconeProprio == null ? Icones.Obter(caminhoIcone, 128) : null;
            UIElement icone;
            if (iconeProprio != null) icone = iconeProprio;
            else if (img != null)
            {
                var i = new Image { Source = img, Width = tam, Height = tam };
                RenderOptions.SetBitmapScalingMode(i, BitmapScalingMode.HighQuality);
                icone = i;
            }
            else icone = Icones.Letra(nome, tam);

            var escala = new ScaleTransform(1, 1);
            var salto = new TranslateTransform(0, 0);
            var transf = new TransformGroup();
            transf.Children.Add(escala);
            transf.Children.Add(salto);
            var caixa = new Border
            {
                Child = icone,
                Width = tam,
                Height = tam,
                VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 1),
                RenderTransform = transf
            };
            var ponto = new Border
            {
                Width = 4,
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = tema.Ponto,
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 1),
                Visibility = Visibility.Hidden
            };
            grade.Children.Add(caixa);
            grade.Children.Add(ponto);

            grade.ToolTip = dica;
            ToolTipService.SetPlacement(grade, PlacementMode.Top);
            ToolTipService.SetInitialShowDelay(grade, 150);

            if (cfg.Animacoes)
            {
                grade.MouseEnter += (s, e) => Animar(escala, 1.3);
                grade.MouseLeave += (s, e) => Animar(escala, 1.0);
            }
            visual = new ItemVisual { Ponto = ponto, Salto = salto, Escala = escala };
            return grade;
        }

        // Icone do menu de apps: grade de quadradinhos coloridos, como o Launchpad
        UIElement CriarBotaoApps()
        {
            var fundo = new LinearGradientBrush(Color.FromRgb(0x5A, 0x5A, 0x62), Color.FromRgb(0x2C, 0x2C, 0x32), 90);
            fundo.Freeze();
            var quadros = new System.Windows.Controls.Primitives.UniformGrid { Rows = 3, Columns = 3, Margin = new Thickness(tam * 0.2) };
            Color[] cores =
            {
                Color.FromRgb(0xFF, 0x45, 0x3A), Color.FromRgb(0xFF, 0x9F, 0x0A), Color.FromRgb(0xFF, 0xD6, 0x0A),
                Color.FromRgb(0x30, 0xD1, 0x58), Color.FromRgb(0x64, 0xD2, 0xFF), Color.FromRgb(0x0A, 0x84, 0xFF),
                Color.FromRgb(0x5E, 0x5C, 0xE6), Color.FromRgb(0xBF, 0x5A, 0xF2), Color.FromRgb(0xFF, 0x37, 0x5F)
            };
            foreach (var c in cores)
                quadros.Children.Add(new Border { Background = Pinta(c), CornerRadius = new CornerRadius(tam * 0.05), Margin = new Thickness(tam * 0.035) });
            var icone = new Border { Width = tam, Height = tam, CornerRadius = new CornerRadius(tam * 0.23), Background = fundo, Child = quadros };
            ItemVisual v;
            var botao = CriarBotao("Aplicativos", "Aplicativos", null, out v, icone);
            botao.MouseLeftButtonUp += (s, e) => { e.Handled = true; shell.AbrirApps(); };
            return botao;
        }

        bool EhLixeira(string caminho)
        {
            return caminho != null && caminho.Equals("shell:RecycleBinFolder", StringComparison.OrdinalIgnoreCase);
        }

        UIElement CriarFixado(ItemDock it)
        {
            ItemVisual v;
            var grade = CriarBotao(it.Nome, it.Nome, it.Caminho, out v);
            v.Caminho = it.Caminho;
            v.Fixado = true;
            grade.MouseLeftButtonUp += (s, e) => { e.Handled = true; AtivarOuAbrir(it, v, grade); };
            grade.MouseRightButtonUp += (s, e) => { e.Handled = true; MenuDoFixado(it, grade); };
            // Botao do meio: abre outra janela do app
            grade.MouseDown += (s, e) =>
            {
                if (e.ChangedButton != MouseButton.Middle) return;
                e.Handled = true;
                if (!EhLixeira(it.Caminho)) { Abrir.Executar(it.Caminho); Pular(v, 2); }
            };
            ReceberArquivos(grade, v, it.Caminho);
            itens.Add(v);
            return grade;
        }

        // Arrastar arquivos para o icone abre com aquele app; para a Lixeira, manda para a Lixeira
        void ReceberArquivos(Grid grade, ItemVisual v, string caminho)
        {
            bool lixeira = EhLixeira(caminho);
            bool exe = caminho != null && caminho.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(caminho);
            if (!lixeira && !exe) return;
            grade.AllowDrop = true;
            grade.DragEnter += (s, e) =>
            {
                if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                Animar(v.Escala, 1.3);
            };
            grade.DragOver += (s, e) =>
            {
                e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
                    ? (lixeira ? DragDropEffects.Move : DragDropEffects.Copy)
                    : DragDropEffects.None;
                e.Handled = true;
            };
            grade.DragLeave += (s, e) => Animar(v.Escala, 1.0);
            grade.Drop += (s, e) =>
            {
                Animar(v.Escala, 1.0);
                var arquivos = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (arquivos == null || arquivos.Length == 0) return;
                e.Handled = true;
                if (lixeira) Lixeira.Enviar(arquivos);
                else
                {
                    try
                    {
                        string args = string.Join(" ", arquivos.Select(a => "\"" + a + "\""));
                        Process.Start(new ProcessStartInfo(caminho, args) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(caminho) });
                        Pular(v, 2);
                    }
                    catch (Exception ex) { Programa.Log("Abrir com: " + ex.Message); }
                }
            };
        }

        static void Animar(ScaleTransform t, double alvo)
        {
            var a = new DoubleAnimation(alvo, TimeSpan.FromMilliseconds(130));
            a.EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            t.BeginAnimation(ScaleTransform.ScaleXProperty, a);
            t.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        }

        // O icone "pula", como no Mac (ao abrir um app ou quando ele pede atencao)
        void Pular(ItemVisual v, int vezes)
        {
            if (v == null || v.Salto == null) return;
            var a = new DoubleAnimation(0, -tam * 0.4, TimeSpan.FromMilliseconds(230))
            {
                AutoReverse = true,
                RepeatBehavior = new RepeatBehavior(vezes),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            v.Salto.BeginAnimation(TranslateTransform.YProperty, a);
        }

        List<IntPtr> JanelasDe(Func<JanelaAberta, bool> filtro)
        {
            return Janelas.Listar(meuPid).Where(filtro).Select(j => j.H).ToList();
        }

        void AtivarOuAbrir(ItemDock it, ItemVisual v, FrameworkElement ancora)
        {
            string caminho = it.Caminho;
            var hs = JanelasDe(j => Janelas.Corresponde(caminho, j.Caminho));
            if (hs.Count > 1)
            {
                // Varias janelas: mostra as miniaturas para escolher qual abrir
                string nome = File.Exists(caminho) ? Janelas.NomeDoExe(caminho) : it.Nome;
                SeletorJanelas.Alternar(ancora, Monitor, tema, nome, caminho, hs);
            }
            else if (hs.Count == 1) Janelas.Ciclar(hs);
            else
            {
                Abrir.Executar(caminho);
                if (!EhLixeira(caminho)) Pular(v, 3);
            }
        }

        // No topo do menu: as janelas abertas do app, para ir direto em uma delas
        void AdicionarJanelas(ContextMenu cm, List<IntPtr> hs, string nomeApp)
        {
            if (hs.Count == 0) return;
            IntPtr frente = Native.GetForegroundWindow();
            foreach (var h in hs)
            {
                var hh = h;
                string titulo = TituloCurto(Native.Titulo(hh), nomeApp);
                var mi = ShellMac.Mi(titulo, () =>
                {
                    if (Native.IsIconic(hh)) Native.ShowWindow(hh, 9);
                    Native.SetForegroundWindow(hh);
                });
                if (Native.IsIconic(hh)) mi.Opacity = 0.6;   // minimizada
                // Marca a janela que esta na frente, como no Mac
                mi.Icon = new TextBlock { Text = hh == frente ? "\u2713" : "", Width = 12, FontFamily = Estilo.Fonte };
                cm.Items.Add(mi);
            }
            cm.Items.Add(new Separator());
        }

        // "Documentos - Explorador de Arquivos" vira "Documentos"
        internal static string TituloCurto(string titulo, string nomeApp)
        {
            if (string.IsNullOrEmpty(titulo)) return nomeApp ?? "Janela";
            if (!string.IsNullOrEmpty(nomeApp))
            {
                foreach (var sep in new[] { " \u2013 ", " \u2014 ", " - " })
                {
                    string fim = sep + nomeApp;
                    if (titulo.EndsWith(fim, StringComparison.OrdinalIgnoreCase) && titulo.Length > fim.Length)
                    {
                        titulo = titulo.Substring(0, titulo.Length - fim.Length);
                        break;
                    }
                }
            }
            return titulo.Length > 60 ? titulo.Substring(0, 57) + "..." : titulo;
        }

        void FecharTodas(List<IntPtr> hs)
        {
            foreach (var h in hs) Native.PostMessage(h, 0x0010, IntPtr.Zero, IntPtr.Zero);
        }

        void MenuDoFixado(ItemDock it, UIElement alvo)
        {
            var cm = new ContextMenu();
            var hs = JanelasDe(j => Janelas.Corresponde(it.Caminho, j.Caminho));
            string nomeExe = File.Exists(it.Caminho) ? Janelas.NomeDoExe(it.Caminho) : it.Nome;
            AdicionarJanelas(cm, hs, nomeExe);
            cm.Items.Add(ShellMac.Mi(EhLixeira(it.Caminho) ? "Abrir Lixeira" : "Abrir nova janela", () => Abrir.Executar(it.Caminho)));
            if (hs.Count > 0)
                cm.Items.Add(ShellMac.Mi(hs.Count > 1 ? "Fechar as " + hs.Count + " janelas" : "Fechar janela", () => FecharTodas(hs)));
            if (File.Exists(it.Caminho))
                cm.Items.Add(ShellMac.Mi("Mostrar na pasta", () => Process.Start("explorer.exe", "/select,\"" + it.Caminho + "\"")));
            if (EhLixeira(it.Caminho))
                cm.Items.Add(ShellMac.Mi("Esvaziar Lixeira...", Lixeira.Esvaziar));
            cm.Items.Add(ShellMac.Mi("Remover do Dock", () => { DockArquivo.Remover(it.Caminho); shell.RecarregarDock(); }));
            cm.Items.Add(new Separator());
            cm.Items.Add(shell.SubmenuGeral());
            cm.PlacementTarget = alvo;
            cm.Placement = PlacementMode.Top;
            cm.IsOpen = true;
        }

        void MenuDoAberto(string nome, string caminho, string chave, UIElement alvo)
        {
            var cm = new ContextMenu();
            var hs = JanelasDe(j => j.Chave == chave);
            AdicionarJanelas(cm, hs, nome);
            if (caminho != null)
            {
                cm.Items.Add(ShellMac.Mi("Abrir nova janela", () => Abrir.Executar(caminho)));
                cm.Items.Add(ShellMac.Mi("Manter no Dock", () => { DockArquivo.Adicionar(nome, caminho); shell.RecarregarDock(); }));
            }
            cm.Items.Add(ShellMac.Mi(hs.Count > 1 ? "Fechar as " + hs.Count + " janelas" : "Fechar janela", () => FecharTodas(hs)));
            cm.Items.Add(new Separator());
            cm.Items.Add(shell.SubmenuGeral());
            cm.PlacementTarget = alvo;
            cm.Placement = PlacementMode.Top;
            cm.IsOpen = true;
        }

        ItemVisual ItemDoPrograma(string exe)
        {
            if (exe == null) return null;
            var f = itens.FirstOrDefault(i => Janelas.Corresponde(i.Caminho, exe));
            if (f != null) return f;
            return abertos.FirstOrDefault(i => i.Caminho != null && i.Caminho.Equals(exe, StringComparison.OrdinalIgnoreCase));
        }

        public void AtualizarIndicadores(List<JanelaAberta> janelas = null)
        {
            if (janelas == null) janelas = Janelas.Listar(meuPid);

            // Quem pediu atencao deixa de pedir quando a janela vai para a frente
            string frente = Janelas.CaminhoDaJanela(Native.GetForegroundWindow());
            if (frente != null) atencao.Remove(frente);

            // Programas abertos que nao estao fixados, agrupados por programa
            var grupos = new Dictionary<string, List<JanelaAberta>>();
            foreach (var j in janelas)
            {
                var jj = j;
                if (fixados.Any(f => !f.Separador && Janelas.Corresponde(f.Caminho, jj.Caminho))) continue;
                List<JanelaAberta> g;
                if (!grupos.TryGetValue(j.Chave, out g)) { g = new List<JanelaAberta>(); grupos[j.Chave] = g; }
                g.Add(j);
            }
            ordemAbertos.RemoveAll(k => !grupos.ContainsKey(k));
            foreach (var k in grupos.Keys) if (!ordemAbertos.Contains(k)) ordemAbertos.Add(k);

            string assinatura = string.Join("|", ordemAbertos.Select(k => k + ":" + grupos[k].Count));
            if (assinatura != assinaturaAbertos)
            {
                assinaturaAbertos = assinatura;
                painelAbertos.Children.Clear();
                abertos.Clear();
                if (ordemAbertos.Count > 0) painelAbertos.Children.Add(Separador());
                foreach (var chave in ordemAbertos)
                {
                    var g = grupos[chave];
                    string caminho = g[0].Caminho;
                    string nome = caminho != null ? Janelas.NomeDoExe(caminho) : (g[0].Nome ?? "App");
                    string dica = g.Count > 1 ? nome + " (" + g.Count + " janelas)" : nome;
                    ItemVisual v;
                    var botao = CriarBotao(dica, nome, caminho, out v);
                    v.Caminho = caminho;
                    v.Chave = chave;
                    string ch = chave;
                    botao.MouseLeftButtonUp += (s, e) =>
                    {
                        e.Handled = true;
                        var hs = JanelasDe(j => j.Chave == ch);
                        if (hs.Count > 1) SeletorJanelas.Alternar(botao, Monitor, tema, nome, caminho, hs);
                        else Janelas.Ciclar(hs);
                    };
                    botao.MouseRightButtonUp += (s, e) => { e.Handled = true; MenuDoAberto(nome, caminho, ch, botao); };
                    botao.MouseDown += (s, e) =>
                    {
                        if (e.ChangedButton != MouseButton.Middle || caminho == null) return;
                        e.Handled = true;
                        Abrir.Executar(caminho);
                    };
                    if (caminho != null) ReceberArquivos(botao, v, caminho);
                    abertos.Add(v);
                    painelAbertos.Children.Add(botao);
                }
            }

            // Pontinhos: branco = aberto, laranja = pedindo atencao
            foreach (var iv in itens)
            {
                string cam = iv.Caminho;
                bool aberto = janelas.Any(j => Janelas.Corresponde(cam, j.Caminho));
                iv.Ponto.Visibility = aberto ? Visibility.Visible : Visibility.Hidden;
                iv.Ponto.Background = atencao.Any(a => Janelas.Corresponde(cam, a)) ? Laranja : tema.Ponto;
            }
            foreach (var iv in abertos)
            {
                iv.Ponto.Visibility = Visibility.Visible;
                iv.Ponto.Background = iv.Caminho != null && atencao.Contains(iv.Caminho) ? Laranja : tema.Ponto;
            }
        }

        public void Mostrar()
        {
            JanelaUtil.SemAtivacao(Janela);
            // Mesmo tamanho visual em todos os monitores, mesmo com escalas diferentes
            fatorTela = Native.FatorDoMonitor(Monitor, JanelaUtil.Escala(Janela));
            encolher.ScaleX = encolher.ScaleY = fatorTela;
            monitorAbaixo = Tela.Listar().Any(t => t.Area.top == area.bottom && t.Area.left < area.right && t.Area.right > area.left);
            Barra = new AppBar(Janela, AppBar.BASE, Math.Ceiling(alturaReservada * fatorTela), folga * fatorTela, "Dock", area);
            IntPtr h = JanelaUtil.Handle(Janela);
            HwndSource.FromHwnd(h).AddHook(WndProc);
            Barra.Registrar();
            // Avisos do Windows sobre janelas abertas, fechadas e piscando (pedindo atencao)
            msgShellHook = Native.RegisterWindowMessage("SHELLHOOK");
            Native.RegisterShellHookWindow(h);
            Janela.Show();
            AtualizarIndicadores();
        }

        public void Encerrar()
        {
            try { Native.DeregisterShellHookWindow(JanelaUtil.Handle(Janela)); } catch { }
        }

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (Barra != null && msg == (int)Barra.MsgCallback && wParam.ToInt64() == 1) Barra.Posicionar();
            else if (msgShellHook != 0 && msg == (int)msgShellHook)
            {
                long codigo = wParam.ToInt64();
                if (codigo == 1 || codigo == 2) // janela criada / fechada
                {
                    atualizarEmBreve.Stop();
                    atualizarEmBreve.Start();
                }
                else if (codigo == 0x8006) // HSHELL_FLASH: o app esta pedindo atencao
                {
                    string exe = Janelas.CaminhoDaJanela(lParam);
                    if (exe != null && !atencao.Contains(exe))
                    {
                        atencao.Add(exe);
                        var v = ItemDoPrograma(exe);
                        if (v == null) AtualizarIndicadores();
                        v = ItemDoPrograma(exe);
                        Pular(v, 3);
                        AtualizarIndicadores();
                    }
                }
            }
            return IntPtr.Zero;
        }

        bool reservaForcada;
        int registrosReserva;

        // Em alguns monitores o Windows ignora o pedido de reserva do dock e os programas
        // ficam por baixo dele. Nesse caso ajustamos a area util do monitor diretamente.
        public void GarantirReserva()
        {
            if (Barra == null || !Janela.IsVisible || escondido) return;
            var mi = new Native.MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO));
            if (!Native.GetMonitorInfo(Monitor, ref mi)) return;
            // Monitor trocado de tamanho ou de lugar: o MacShell recomeca em seguida, nao mexe agora
            if (mi.rcMonitor.left != area.left || mi.rcMonitor.top != area.top ||
                mi.rcMonitor.right != area.right || mi.rcMonitor.bottom != area.bottom) return;
            int alvo = area.bottom - Barra.EspessuraPx;
            bool sobrando = mi.rcWork.bottom > alvo + 2;                     // programas por baixo do dock
            bool apertado = reservaForcada && mi.rcWork.bottom < alvo - 2;   // dock encolheu
            if (!sobrando && !apertado) return;
            var r = mi.rcWork;
            r.bottom = alvo;
            bool ok = Native.SystemParametersInfo(0x002F, 0, ref r, 0x2); // SPI_SETWORKAREA
            if (ok) reservaForcada = true;
            if (registrosReserva++ < 5)
                Programa.Log(string.Format("Reserva: trabalho=({0},{1})-({2},{3}) alvo={4} ok={5} erro={6}",
                    mi.rcWork.left, mi.rcWork.top, mi.rcWork.right, mi.rcWork.bottom, alvo, ok, Marshal.GetLastWin32Error()));
        }

        public void LiberarReserva()
        {
            if (!reservaForcada) return;
            var mi = new Native.MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO));
            if (!Native.GetMonitorInfo(Monitor, ref mi)) return;
            var r = mi.rcWork;
            r.bottom = area.bottom;
            Native.SystemParametersInfo(0x002F, 0, ref r, 0x2);
            reservaForcada = false;
        }

        // Dock menor quando a janela da frente esta maximizada: a janela ganha o espaco de baixo
        public void Compactar(bool sim)
        {
            if (cfg.EsconderDockMaximizado) { Esconder(sim); return; }
            if (!cfg.EncolherDockMaximizado) return;
            if (sim == compacto || Barra == null) return;
            compacto = sim;
            double fator = (sim ? Math.Min(1.0, cfg.TamanhoIconeMaximizado / tam) : 1.0) * fatorTela;
            var a = new DoubleAnimation(fator, TimeSpan.FromMilliseconds(180)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
            encolher.BeginAnimation(ScaleTransform.ScaleXProperty, a);
            encolher.BeginAnimation(ScaleTransform.ScaleYProperty, a);
            Barra.DefinirEspessura(Math.Ceiling(alturaReservada * fator));
            GarantirReserva();
        }

        public void Visivel(bool v)
        {
            if (v) Janela.Show(); else Janela.Hide();
        }

        // Volta a reservar o espaco do dock (ou nao, se ele estiver escondido)
        public void Reservar()
        {
            if (Barra == null) return;
            if (escondido) Barra.Remover(); else Barra.Registrar();
        }

        // Como no Mac: com janela maximizada o dock sai da tela, a janela ganha o espaco de baixo
        // e o dock aparece por cima dela quando o mouse encosta na borda de baixo
        public void Esconder(bool sim)
        {
            if (sim == escondido || Barra == null) return;
            escondido = sim;
            espiando = false;
            if (sim)
            {
                LiberarReserva();
                Barra.Remover();
                Deslizar(false);
                if (vigiaMouse == null)
                {
                    vigiaMouse = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
                    vigiaMouse.Tick += (s, e) => { try { VigiarMouse(); } catch { } };
                }
                vigiaMouse.Start();
            }
            else
            {
                if (vigiaMouse != null) vigiaMouse.Stop();
                Barra.Registrar();
                Deslizar(true);
            }
        }

        void Deslizar(bool mostrar)
        {
            double y = mostrar ? 0 : (alturaReservada + 12) * fatorTela;
            var a = new DoubleAnimation(y, TimeSpan.FromMilliseconds(mostrar ? 160 : 220))
            {
                EasingFunction = new QuadraticEase { EasingMode = mostrar ? EasingMode.EaseOut : EasingMode.EaseIn }
            };
            deslize.BeginAnimation(TranslateTransform.YProperty, a);
        }

        void VigiarMouse()
        {
            if (!escondido || !Janela.IsVisible) return;
            Native.POINT p;
            if (!Native.GetCursorPos(out p)) return;
            bool nesteMonitor = p.x >= area.left && p.x < area.right && p.y >= area.top && p.y < area.bottom;
            if (!espiando)
            {
                // Mouse encostado na borda de baixo deste monitor
                if (nesteMonitor && p.y >= area.bottom - (monitorAbaixo ? 8 : 2) && Mouse.LeftButton != MouseButtonState.Pressed)
                {
                    espiando = true;
                    saiuEm = DateTime.MinValue;
                    Deslizar(true);
                }
                return;
            }
            // Menu do dock aberto: continua visivel
            if (Mouse.Captured != null) { saiuEm = DateTime.MinValue; return; }
            int topoDock = area.bottom - Barra.EspessuraPx - (int)(folga * fatorTela * JanelaUtil.Escala(Janela)) / 2;
            bool perto = nesteMonitor && p.y >= topoDock;
            if (perto) { saiuEm = DateTime.MinValue; return; }
            if (saiuEm == DateTime.MinValue) { saiuEm = DateTime.Now; return; }
            if ((DateTime.Now - saiuEm).TotalMilliseconds < 450) return;
            espiando = false;
            Deslizar(false);
        }
    }

    // ------------------------------------------------------------------ Seletor de janelas
    // Clique num icone do dock com 2+ janelas: miniaturas ao vivo de cada uma, para escolher qual abrir.
    // As miniaturas sao do proprio Windows (DWM): nao gastam nada a mais e se mexem junto com a janela.
    class SeletorJanelas
    {
        [StructLayout(LayoutKind.Sequential)]
        struct PropsMiniatura
        {
            public int dwFlags;
            public Native.RECT rcDestination;
            public Native.RECT rcSource;
            public byte opacity;
            public int fVisible;
            public int fSourceClientAreaOnly;
        }
        [StructLayout(LayoutKind.Sequential)] struct Tamanho { public int cx, cy; }
        [DllImport("dwmapi.dll")] static extern int DwmRegisterThumbnail(IntPtr destino, IntPtr origem, out IntPtr miniatura);
        [DllImport("dwmapi.dll")] static extern int DwmUnregisterThumbnail(IntPtr miniatura);
        [DllImport("dwmapi.dll")] static extern int DwmUpdateThumbnailProperties(IntPtr miniatura, ref PropsMiniatura p);
        [DllImport("dwmapi.dll")] static extern int DwmQueryThumbnailSourceSize(IntPtr miniatura, out Tamanho t);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int atributo, ref int valor, int tamanho);

        class Cartao
        {
            public IntPtr H;
            public Border Fundo, Area;
            public IntPtr Miniatura;
            public bool Minimizada;
        }

        static SeletorJanelas aberto;
        static FrameworkElement ultimaAncora;
        static DateTime fechouEm = DateTime.MinValue;

        readonly Window janela;
        readonly StackPanel conteudo;
        readonly WrapPanel grade;
        readonly TextBlock contagem;
        readonly FrameworkElement ancora;
        readonly IntPtr monitor;
        readonly Tema tema;
        readonly string nomeApp;
        readonly List<Cartao> cartoes = new List<Cartao>();
        readonly double largura, altura;   // area de cada miniatura
        IntPtr hJanela;
        int selecionado;
        bool fechando;

        // Clicar no mesmo icone com o seletor aberto fecha; em outro icone, troca
        public static void Alternar(FrameworkElement ancora, IntPtr monitor, Tema tema, string nomeApp, string caminhoIcone, List<IntPtr> hs)
        {
            if (aberto != null)
            {
                bool mesmo = aberto.ancora == ancora;
                aberto.Fechar();
                if (mesmo) return;
            }
            else if (ancora == ultimaAncora && (DateTime.Now - fechouEm).TotalMilliseconds < 400) return; // acabou de fechar por este clique
            try { aberto = new SeletorJanelas(ancora, monitor, tema, nomeApp, caminhoIcone, hs); }
            catch (Exception ex)
            {
                Programa.Log("Seletor de janelas: " + ex.Message);
                aberto = null;
                Janelas.Ciclar(hs);
            }
        }

        SeletorJanelas(FrameworkElement ancora, IntPtr monitor, Tema tema, string nomeApp, string caminhoIcone, List<IntPtr> hs)
        {
            this.ancora = ancora;
            this.monitor = monitor;
            this.tema = tema;
            this.nomeApp = nomeApp;
            IntPtr frente = Native.GetForegroundWindow();
            bool escuro = Cor(tema.Texto).R > 128;
            var corFundo = Cor(tema.FundoMenu);
            corFundo.A = 255;   // as miniaturas do Windows precisam de uma janela sem transparencia
            largura = hs.Count > 8 ? 160 : 200;
            altura = Math.Round(largura * 0.625);

            janela = new Window
            {
                Title = "MacShell Janelas",
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                SizeToContent = SizeToContent.WidthAndHeight,
                Background = new SolidColorBrush(corFundo),
                Left = -32000,
                Top = -32000,
                UseLayoutRounding = true
            };
            TextOptions.SetTextFormattingMode(janela, TextFormattingMode.Display);

            conteudo = new StackPanel { Margin = new Thickness(10, 10, 10, 8) };
            var cab = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 8, 6) };
            cab.Children.Add(new TextBlock { Text = nomeApp ?? "Janelas", FontFamily = Estilo.Fonte, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = tema.Texto });
            contagem = new TextBlock { FontFamily = Estilo.Fonte, FontSize = 12, Foreground = tema.TextoFraco, Margin = new Thickness(8, 0, 0, 0) };
            cab.Children.Add(contagem);
            conteudo.Children.Add(cab);
            grade = new WrapPanel { MaxWidth = 4 * (largura + 16) + 1 };
            conteudo.Children.Add(grade);
            janela.Content = conteudo;

            ImageSource icone = null;
            try { if (caminhoIcone != null) icone = Icones.Obter(caminhoIcone, 48); } catch { }
            var realce = new SolidColorBrush(escuro ? Color.FromArgb(0x1C, 255, 255, 255) : Color.FromArgb(0x14, 0, 0, 0));
            foreach (var h in hs) cartoes.Add(CriarCartao(h, h == frente, icone, realce));
            AtualizarContagem();
            // Comeca na proxima janela (a da frente ja esta aberta), como o Alt+Tab
            int iFrente = cartoes.FindIndex(c => c.H == frente);
            selecionado = iFrente >= 0 ? (iFrente + 1) % cartoes.Count : 0;
            MarcarSelecao();

            janela.SourceInitialized += (s, e) =>
            {
                IntPtr h = new WindowInteropHelper(janela).Handle;
                Native.SetWindowLong(h, -20, Native.GetWindowLong(h, -20) | 0x80);   // fora do Alt+Tab
                try { int canto = 2; DwmSetWindowAttribute(h, 33, ref canto, 4); } catch { }
                try { int sim = escuro ? 1 : 0; DwmSetWindowAttribute(h, 20, ref sim, 4); } catch { }
            };
            janela.Deactivated += (s, e) => Fechar();   // clicou fora
            janela.PreviewKeyDown += AoTeclar;
            janela.Closed += (s, e) => SoltarMiniaturas();

            janela.Show();
            hJanela = new WindowInteropHelper(janela).Handle;
            double fator = Native.FatorDoMonitor(monitor, JanelaUtil.Escala(janela));
            if (Math.Abs(fator - 1) > 0.01) conteudo.LayoutTransform = new ScaleTransform(fator, fator);
            janela.UpdateLayout();
            Posicionar();
            janela.Activate();
            janela.Dispatcher.BeginInvoke(new Action(AtualizarMiniaturas), DispatcherPriority.Loaded);
        }

        static Color Cor(Brush b)
        {
            var s = b as SolidColorBrush;
            return s != null ? s.Color : Colors.Gray;
        }

        Cartao CriarCartao(IntPtr h, bool naFrente, ImageSource icone, Brush realce)
        {
            var c = new Cartao { H = h, Minimizada = Native.IsIconic(h) };
            c.Area = new Border
            {
                Width = largura, Height = altura, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(2),
                BorderBrush = Brushes.Transparent, Background = new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0))
            };
            if (c.Minimizada)
            {
                // O Windows nao desenha miniatura de janela minimizada: mostra o icone do app
                var min = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0.6 };
                if (icone != null) min.Children.Add(new Image { Source = icone, Width = 40, Height = 40 });
                min.Children.Add(new TextBlock { Text = "Minimizada", FontFamily = Estilo.Fonte, FontSize = 12, Foreground = tema.TextoFraco, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) });
                c.Area.Child = min;
            }

            // "Documentos – Explorador de Arquivos" vira "Documentos" (o nome do app ja esta no cabecalho)
            string completo = Native.Titulo(h);
            string titulo = DockJanela.TituloCurto(completo, nomeApp);
            if (string.IsNullOrEmpty(completo)) completo = titulo;
            var linha = new Grid { Margin = new Thickness(2, 6, 0, 0), Width = largura };
            linha.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            linha.ColumnDefinitions.Add(new ColumnDefinition());
            linha.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var ponto = new System.Windows.Shapes.Ellipse
            {
                Width = 6, Height = 6, Fill = tema.Selecao, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
                Visibility = naFrente ? Visibility.Visible : Visibility.Collapsed, ToolTip = "Janela na frente"
            };
            linha.Children.Add(ponto);
            var txt = new TextBlock { Text = titulo, FontFamily = Estilo.Fonte, FontSize = 12, Foreground = tema.Texto, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = completo };
            Grid.SetColumn(txt, 1);
            linha.Children.Add(txt);
            var fechar = new Border
            {
                Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = Brushes.Transparent, Margin = new Thickness(4, 0, 0, 0),
                Visibility = Visibility.Hidden, Cursor = Cursors.Hand, ToolTip = "Fechar esta janela",
                Child = new TextBlock { Text = "\uE711", FontFamily = Estilo.FonteIcones, FontSize = 10, Foreground = tema.Texto, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            fechar.MouseEnter += (s, e) => fechar.Background = tema.Destaque;
            fechar.MouseLeave += (s, e) => fechar.Background = Brushes.Transparent;
            fechar.MouseLeftButtonUp += (s, e) => { e.Handled = true; FecharJanela(c); };
            Grid.SetColumn(fechar, 2);
            linha.Children.Add(fechar);

            var pilha = new StackPanel();
            pilha.Children.Add(c.Area);
            pilha.Children.Add(linha);
            c.Fundo = new Border { Padding = new Thickness(6), CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Margin = new Thickness(2), Child = pilha, Cursor = Cursors.Hand };
            c.Fundo.MouseEnter += (s, e) => { c.Fundo.Background = realce; fechar.Visibility = Visibility.Visible; };
            c.Fundo.MouseLeave += (s, e) => { c.Fundo.Background = Brushes.Transparent; fechar.Visibility = Visibility.Hidden; };
            c.Fundo.MouseLeftButtonUp += (s, e) => { e.Handled = true; Ativar(c); };
            grade.Children.Add(c.Fundo);
            return c;
        }

        void AtualizarContagem()
        {
            contagem.Text = cartoes.Count + (cartoes.Count == 1 ? " janela" : " janelas");
        }

        void MarcarSelecao()
        {
            for (int i = 0; i < cartoes.Count; i++)
                cartoes[i].Area.BorderBrush = i == selecionado ? tema.Selecao : Brushes.Transparent;
        }

        // Logo acima do icone, centralizado nele e sem sair do monitor
        void Posicionar()
        {
            var mi = new Native.MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO));
            if (!Native.GetMonitorInfo(monitor, ref mi)) return;
            double esc = JanelaUtil.Escala(janela);
            Point a = ancora.PointToScreen(new Point(0, 0));
            Point b = ancora.PointToScreen(new Point(ancora.ActualWidth, 0));
            double largPx = janela.ActualWidth * esc, altPx = janela.ActualHeight * esc;
            double x = (a.X + b.X) / 2 - largPx / 2;
            double y = Math.Min(a.Y, b.Y) - altPx - 10 * esc;
            var r = mi.rcMonitor;
            x = Math.Max(r.left + 8, Math.Min(x, r.right - 8 - largPx));
            y = Math.Max(r.top + 8, y);
            janela.Left = x / esc;
            janela.Top = y / esc;
        }

        // Liga cada miniatura do Windows ao seu lugar no cartao (em pixels reais)
        void AtualizarMiniaturas()
        {
            if (fechando || hJanela == IntPtr.Zero) return;
            double esc = JanelaUtil.Escala(janela);
            foreach (var c in cartoes)
            {
                if (c.Minimizada) continue;
                if (c.Miniatura == IntPtr.Zero)
                {
                    IntPtr m;
                    if (DwmRegisterThumbnail(hJanela, c.H, out m) != 0) continue;
                    c.Miniatura = m;
                }
                Rect r = c.Area.TransformToAncestor(janela).TransformBounds(new Rect(0, 0, c.Area.ActualWidth, c.Area.ActualHeight));
                double borda = 4 * (r.Width / Math.Max(1, c.Area.ActualWidth));   // por dentro da borda de selecao
                double x0 = (r.Left + borda) * esc, y0 = (r.Top + borda) * esc;
                double w = (r.Width - 2 * borda) * esc, h = (r.Height - 2 * borda) * esc;
                Tamanho t;
                if (DwmQueryThumbnailSourceSize(c.Miniatura, out t) == 0 && t.cx > 0 && t.cy > 0)
                {
                    double k = Math.Min(w / t.cx, h / t.cy);
                    double nw = t.cx * k, nh = t.cy * k;
                    x0 += (w - nw) / 2;
                    y0 += (h - nh) / 2;
                    w = nw;
                    h = nh;
                }
                var p = new PropsMiniatura { dwFlags = 0x1 | 0x4 | 0x8 | 0x10, opacity = 255, fVisible = 1, fSourceClientAreaOnly = 0 };
                p.rcDestination = new Native.RECT { left = (int)Math.Round(x0), top = (int)Math.Round(y0), right = (int)Math.Round(x0 + w), bottom = (int)Math.Round(y0 + h) };
                DwmUpdateThumbnailProperties(c.Miniatura, ref p);
            }
        }

        void SoltarMiniaturas()
        {
            foreach (var c in cartoes)
                if (c.Miniatura != IntPtr.Zero) { DwmUnregisterThumbnail(c.Miniatura); c.Miniatura = IntPtr.Zero; }
        }

        void Ativar(Cartao c)
        {
            if (fechando) return;
            if (Native.IsIconic(c.H)) Native.ShowWindow(c.H, 9);   // SW_RESTORE
            Native.SetForegroundWindow(c.H);
            Fechar();
        }

        // O "x" do cartao: pede para aquela janela fechar (o app ainda pode perguntar se quer salvar)
        void FecharJanela(Cartao c)
        {
            Native.PostMessage(c.H, 0x0010, IntPtr.Zero, IntPtr.Zero);   // WM_CLOSE
            if (c.Miniatura != IntPtr.Zero) { DwmUnregisterThumbnail(c.Miniatura); c.Miniatura = IntPtr.Zero; }
            int i = cartoes.IndexOf(c);
            cartoes.Remove(c);
            grade.Children.Remove(c.Fundo);
            if (cartoes.Count == 0) { Fechar(); return; }
            if (selecionado >= cartoes.Count || selecionado > i) selecionado = Math.Max(0, Math.Min(selecionado - 1, cartoes.Count - 1));
            AtualizarContagem();
            MarcarSelecao();
            janela.UpdateLayout();
            Posicionar();
            janela.Dispatcher.BeginInvoke(new Action(AtualizarMiniaturas), DispatcherPriority.Loaded);
        }

        void AoTeclar(object s, KeyEventArgs e)
        {
            int n = cartoes.Count;
            if (n == 0) return;
            int colunas = Math.Min(4, n);
            switch (e.Key)
            {
                case Key.Escape: Fechar(); break;
                case Key.Enter: case Key.Space: Ativar(cartoes[selecionado]); break;
                case Key.Right: case Key.Tab: selecionado = (selecionado + 1) % n; break;
                case Key.Left: selecionado = (selecionado - 1 + n) % n; break;
                case Key.Down: if (selecionado + colunas < n) selecionado += colunas; break;
                case Key.Up: if (selecionado - colunas >= 0) selecionado -= colunas; break;
                default: return;
            }
            e.Handled = true;
            if (!fechando) MarcarSelecao();
        }

        void Fechar()
        {
            if (fechando) return;
            fechando = true;
            if (aberto == this) aberto = null;
            ultimaAncora = ancora;
            fechouEm = DateTime.Now;
            try { janela.Close(); } catch { }
        }
    }


    // Enviar arquivos para a Lixeira (com opcao de desfazer) e esvaziar
    static class Lixeira
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string pTo;
            public ushort fFlags;
            public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHEmptyRecycleBin(IntPtr hwnd, string raiz, uint flags);

        public static void Enviar(string[] arquivos)
        {
            try
            {
                var op = new SHFILEOPSTRUCT
                {
                    wFunc = 3,                                   // FO_DELETE
                    pFrom = string.Join("\0", arquivos) + "\0\0",
                    fFlags = 0x40 | 0x10                         // FOF_ALLOWUNDO | FOF_NOCONFIRMATION
                };
                SHFileOperation(ref op);
            }
            catch (Exception ex) { Programa.Log("Lixeira: " + ex.Message); }
        }

        public static void Esvaziar()
        {
            try { SHEmptyRecycleBin(IntPtr.Zero, null, 0); }   // o Windows pede confirmacao
            catch (Exception ex) { Programa.Log("Esvaziar: " + ex.Message); }
        }
    }

    // ------------------------------------------------------------------ Sensores (mesmos contadores do Gerenciador de Tarefas)
    class Sensores
    {
        [StructLayout(LayoutKind.Explicit)]
        struct PDH_VALOR
        {
            [FieldOffset(0)] public uint Status;
            [FieldOffset(8)] public double Valor;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhOpenQuery(string fonte, IntPtr usuario, out IntPtr consulta);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounter(IntPtr consulta, string caminho, IntPtr usuario, out IntPtr contador);
        [DllImport("pdh.dll")] static extern int PdhCollectQueryData(IntPtr consulta);
        [DllImport("pdh.dll")] static extern int PdhCloseQuery(IntPtr consulta);
        [DllImport("pdh.dll")] static extern int PdhGetFormattedCounterValue(IntPtr contador, uint formato, IntPtr tipo, out PDH_VALOR valor);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhGetFormattedCounterArray(IntPtr contador, uint formato, ref uint tamanho, out uint quantidade, IntPtr itens);
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

        const uint DOUBLE = 0x200, SEM_LIMITE = 0x8000;
        // Os contadores da placa de video ficam numa consulta separada: sao os mais pesados (um por motor de
        // cada programa) e nao sao lidos enquanto o PerfilCerto informa a NVIDIA
        IntPtr consulta, consultaGpu, cpuUso, cpuDesempenho, discoOcioso, redeRecebe, redeEnvia, gpuMotores, gpuMemoria;
        readonly double mhzBase;
        public readonly double VramTotalGB;

        public double Cpu, CpuGHz, MemUsadaGB, MemTotalGB, MemPct, Gpu, VramUsadaGB, Disco, RedeDown, RedeUp;

        public Sensores()
        {
            try
            {
                if (PdhOpenQuery(null, IntPtr.Zero, out consulta) != 0) { consulta = IntPtr.Zero; return; }
                cpuUso = Adicionar(@"\Processor Information(_Total)\% Processor Utility");
                cpuDesempenho = Adicionar(@"\Processor Information(_Total)\% Processor Performance");
                discoOcioso = Adicionar(@"\PhysicalDisk(_Total)\% Idle Time");
                redeRecebe = Adicionar(@"\Network Interface(*)\Bytes Received/sec");
                redeEnvia = Adicionar(@"\Network Interface(*)\Bytes Sent/sec");
                PdhCollectQueryData(consulta);
                if (PdhOpenQuery(null, IntPtr.Zero, out consultaGpu) == 0)
                {
                    gpuMotores = Adicionar(consultaGpu, @"\GPU Engine(*)\Utilization Percentage");
                    gpuMemoria = Adicionar(consultaGpu, @"\GPU Adapter Memory(*)\Dedicated Usage");
                    PdhCollectQueryData(consultaGpu);
                }
                else consultaGpu = IntPtr.Zero;
            }
            catch (Exception ex) { Programa.Log("Sensores: " + ex.Message); }

            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                    if (k != null) mhzBase = Convert.ToDouble(k.GetValue("~MHz", 0));
            }
            catch { }
            VramTotalGB = LerVramTotal();
        }

        IntPtr Adicionar(string caminho) { return Adicionar(consulta, caminho); }

        static IntPtr Adicionar(IntPtr q, string caminho)
        {
            IntPtr c;
            return PdhAddEnglishCounter(q, caminho, IntPtr.Zero, out c) == 0 ? c : IntPtr.Zero;
        }

        // Tamanho da memoria de video informado pelo driver (fica no registro)
        static double LerVramTotal()
        {
            double maior = 0;
            try
            {
                using (var classe = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                {
                    if (classe == null) return 0;
                    foreach (var nome in classe.GetSubKeyNames())
                    {
                        try
                        {
                            using (var k = classe.OpenSubKey(nome))
                            {
                                if (k == null) continue;
                                object v = k.GetValue("HardwareInformation.qwMemorySize") ?? k.GetValue("HardwareInformation.MemorySize");
                                double bytes = 0;
                                if (v is long) bytes = (long)v;
                                else if (v is int) bytes = (uint)(int)v;
                                else if (v is byte[])
                                {
                                    var b = (byte[])v;
                                    bytes = b.Length >= 8 ? BitConverter.ToUInt64(b, 0) : b.Length >= 4 ? BitConverter.ToUInt32(b, 0) : 0;
                                }
                                maior = Math.Max(maior, bytes / 1073741824.0);
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return maior;
        }

        double Valor(IntPtr c, uint formato)
        {
            if (c == IntPtr.Zero) return 0;
            PDH_VALOR v;
            if (PdhGetFormattedCounterValue(c, DOUBLE | formato, IntPtr.Zero, out v) != 0 || v.Status > 1) return 0;
            return v.Valor;
        }

        List<KeyValuePair<string, double>> Lista(IntPtr c)
        {
            var r = new List<KeyValuePair<string, double>>();
            if (c == IntPtr.Zero) return r;
            uint tamanho = 0, n;
            PdhGetFormattedCounterArray(c, DOUBLE | SEM_LIMITE, ref tamanho, out n, IntPtr.Zero);
            if (tamanho == 0) return r;
            IntPtr buf = Marshal.AllocHGlobal((int)tamanho);
            try
            {
                if (PdhGetFormattedCounterArray(c, DOUBLE | SEM_LIMITE, ref tamanho, out n, buf) != 0) return r;
                int passo = IntPtr.Size + 16; // nome + PDH_FMT_COUNTERVALUE
                for (int i = 0; i < n; i++)
                {
                    IntPtr item = IntPtr.Add(buf, i * passo);
                    string nome = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item));
                    int status = Marshal.ReadInt32(item, IntPtr.Size);
                    double valor = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, IntPtr.Size + 8));
                    if (status <= 1 && nome != null) r.Add(new KeyValuePair<string, double>(nome, valor));
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
            return r;
        }

        // VPN, maquinas virtuais e adaptadores internos repetem o trafego da placa de verdade
        static readonly string[] redesVirtuais =
        {
            "virtual", "vethernet", "hyper-v", "vmware", "virtualbox", "loopback", "isatap", "teredo",
            "tap-", "wireguard", "tunnel", "wan miniport", "pseudo", "vpn", "npcap", "kernel debug"
        };

        static bool RedeFisica(string nome)
        {
            string n = (nome ?? "").ToLowerInvariant();
            return !redesVirtuais.Any(v => n.Contains(v));
        }

        static string Entre(string s, string ini, string fim)
        {
            int a = s.IndexOf(ini, StringComparison.Ordinal);
            if (a < 0) return "";
            a += ini.Length;
            int b = fim == null ? s.Length : s.IndexOf(fim, a, StringComparison.Ordinal);
            return b < 0 ? s.Substring(a) : s.Substring(a, b - a);
        }

        public void Ler() { Ler(true); }

        // lerGpu = false: o PerfilCerto ja informou a placa NVIDIA; Gpu e VramUsadaGB ficam como estavam
        public void Ler(bool lerGpu)
        {
            if (consulta != IntPtr.Zero)
            {
                PdhCollectQueryData(consulta);
                Cpu = Math.Min(100, Valor(cpuUso, SEM_LIMITE));
                CpuGHz = mhzBase * Valor(cpuDesempenho, SEM_LIMITE) / 100.0 / 1000.0;
                Disco = Math.Max(0, Math.Min(100, 100 - Valor(discoOcioso, 0)));
                RedeDown = Lista(redeRecebe).Where(x => RedeFisica(x.Key)).Sum(x => x.Value);
                RedeUp = Lista(redeEnvia).Where(x => RedeFisica(x.Key)).Sum(x => x.Value);
            }

            if (lerGpu && consultaGpu != IntPtr.Zero)
            {
                PdhCollectQueryData(consultaGpu);
                // Igual ao Gerenciador: por placa, soma o uso de cada tipo de motor e pega o maior
                var porMotor = new Dictionary<string, double>();
                foreach (var kv in Lista(gpuMotores))
                {
                    string chave = Entre(kv.Key, "luid_", "_phys") + "|" + Entre(kv.Key, "engtype_", null);
                    double atual;
                    porMotor.TryGetValue(chave, out atual);
                    porMotor[chave] = atual + kv.Value;
                }
                Gpu = porMotor.Count > 0 ? Math.Min(100, porMotor.Values.Max()) : 0;
                var mem = Lista(gpuMemoria);
                VramUsadaGB = mem.Count > 0 ? mem.Max(x => x.Value) / 1073741824.0 : 0;
            }

            var m = new MEMORYSTATUSEX();
            m.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            if (GlobalMemoryStatusEx(ref m))
            {
                MemTotalGB = m.ullTotalPhys / 1073741824.0;
                MemUsadaGB = (m.ullTotalPhys - m.ullAvailPhys) / 1073741824.0;
                MemPct = m.dwMemoryLoad;
            }
        }

        public void Fechar()
        {
            if (consulta != IntPtr.Zero) PdhCloseQuery(consulta);
            if (consultaGpu != IntPtr.Zero) PdhCloseQuery(consultaGpu);
            consulta = consultaGpu = IntPtr.Zero;
        }
    }


    // ------------------------------------------------------------------ Canal de estado do PerfilCerto
    // O PerfilCerto publica o que ja mede (perfil, temperaturas, placa NVIDIA) num pipe de mao unica, so do
    // usuario. Com ele aberto, os widgets usam esses dados em vez de medir de novo; sem ele, o MacShell mede
    // sozinho, como antes. Formato: CANAL-DE-ESTADO.md do PerfilCerto. Nada e enviado ao PerfilCerto.
    class EstadoPerfilCerto
    {
        public DateTime Recebido;
        public string Perfil, PerfilNome, Teste, TrocandoPara, GpuEstado;
        public double? CpuTemp, GpuTemp, GpuUso, VramMb, VramTotalMb, LimiteCarga;

        public bool Ocupado { get { return Teste != null || TrocandoPara != null; } }
    }

    static class CanalPerfilCerto
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool WaitNamedPipe(string nome, uint ms);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint pid);

        static EstadoPerfilCerto ultimo;
        static Thread leitor;
        static bool avisouErro;

        // null quando o PerfilCerto esta fechado ou parou de mandar dados ha mais de 6 s
        public static EstadoPerfilCerto Atual
        {
            get
            {
                var e = Volatile.Read(ref ultimo);
                return e != null && (DateTime.Now - e.Recebido).TotalSeconds < 6 ? e : null;
            }
        }

        public static void Iniciar()
        {
            if (leitor != null) return;
            leitor = new Thread(Ouvir) { IsBackground = true, Name = "canal-perfilcerto", Priority = ThreadPriority.BelowNormal };
            leitor.Start();
        }

        static void Ouvir()
        {
            string nome;
            try
            {
                using (var id = System.Security.Principal.WindowsIdentity.GetCurrent())
                    nome = "PerfilCerto.estado." + (id.User != null ? id.User.Value : "sem-usuario");
            }
            catch (Exception ex) { Programa.Log("Canal do PerfilCerto: " + ex.Message); return; }

            bool conectado = false;
            while (true)
            {
                try
                {
                    // WaitNamedPipe responde na hora quando o pipe nao existe (Connect ficaria girando ate o prazo)
                    if (WaitNamedPipe(@"\\.\pipe\" + nome, 1000))
                        using (var pipe = new System.IO.Pipes.NamedPipeClientStream(".", nome, System.IO.Pipes.PipeDirection.In))
                        {
                            pipe.Connect(2000);
                            if (DoPerfilCerto(pipe))
                            {
                                if (!conectado) Programa.Log("Canal do PerfilCerto: conectado");
                                conectado = true;
                                using (var r = new StreamReader(pipe, new UTF8Encoding(false)))
                                {
                                    string linha;
                                    while ((linha = r.ReadLine()) != null)
                                    {
                                        var e = Interpretar(linha);
                                        if (e != null) Volatile.Write(ref ultimo, e);
                                    }
                                }
                            }
                        }
                }
                catch (TimeoutException) { }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (Exception ex) { Programa.Log("Canal do PerfilCerto: " + ex.Message); }
                Volatile.Write(ref ultimo, null);
                Thread.Sleep(10000); // PerfilCerto fechado: tenta de novo a cada 10 s
            }
        }

        // So aceita dados do proprio PerfilCerto (outro programa poderia criar um pipe com o mesmo nome)
        static bool DoPerfilCerto(System.IO.Pipes.NamedPipeClientStream pipe)
        {
            uint pid;
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out pid)) return false;
            string caminho = Native.CaminhoProcesso(pid);
            return caminho != null && Path.GetFileName(caminho).IndexOf("perfilcerto", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal static EstadoPerfilCerto Interpretar(string linha)
        {
            try
            {
                var d = JsonSimples.Ler(linha) as Dictionary<string, object>;
                if (d == null || Num(d, "v") == null) return null;
                var cpu = Obj(d, "cpu");
                var gpu = Obj(d, "gpu");
                var energia = Obj(d, "energia");
                // A hora da medicao (e nao a da chegada): ao conectar, a primeira mensagem pode ser antiga
                DateTime hora;
                if (!DateTime.TryParseExact(Txt(d, "hora"), "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out hora) ||
                    hora > DateTime.Now.AddSeconds(5)) hora = DateTime.Now;
                return new EstadoPerfilCerto
                {
                    Recebido = hora,
                    Perfil = Txt(d, "perfil"),
                    PerfilNome = Txt(d, "perfil_nome"),
                    Teste = Txt(d, "teste"),
                    TrocandoPara = Txt(d, "trocando_para"),
                    GpuEstado = Txt(gpu, "estado"),
                    CpuTemp = Num(cpu, "temp"),
                    GpuTemp = Num(gpu, "temp"),
                    GpuUso = Num(gpu, "uso"),
                    VramMb = Num(gpu, "vram_mb"),
                    VramTotalMb = Num(gpu, "vram_total_mb"),
                    LimiteCarga = Num(energia, "limite")
                };
            }
            catch (Exception ex)
            {
                if (!avisouErro) Programa.Log("Canal do PerfilCerto: mensagem invalida: " + ex.Message);
                avisouErro = true;
                return null;
            }
        }

        static Dictionary<string, object> Obj(Dictionary<string, object> d, string k)
        {
            object v;
            return d != null && d.TryGetValue(k, out v) ? v as Dictionary<string, object> : null;
        }

        static string Txt(Dictionary<string, object> d, string k)
        {
            object v;
            return d != null && d.TryGetValue(k, out v) ? v as string : null;
        }

        static double? Num(Dictionary<string, object> d, string k)
        {
            object v;
            if (d == null || !d.TryGetValue(k, out v) || !(v is double)) return null;
            return (double)v;
        }
    }

    // Leitor de JSON pequeno: objetos, listas, textos, numeros, true, false e null
    static class JsonSimples
    {
        public static object Ler(string s)
        {
            int i = 0;
            object v = Valor(s, ref i);
            Espacos(s, ref i);
            if (i != s.Length) throw new FormatException("sobrou texto depois do JSON");
            return v;
        }

        static void Espacos(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }

        static void Esperar(string s, ref int i, char c)
        {
            if (i >= s.Length || s[i] != c) throw new FormatException("esperava " + c);
            i++;
        }

        static bool Palavra(string s, ref int i, string p)
        {
            if (i + p.Length > s.Length || string.CompareOrdinal(s, i, p, 0, p.Length) != 0) return false;
            i += p.Length;
            return true;
        }

        static object Valor(string s, ref int i)
        {
            Espacos(s, ref i);
            if (i >= s.Length) throw new FormatException("JSON incompleto");
            char c = s[i];
            if (c == '{')
            {
                var d = new Dictionary<string, object>();
                i++;
                Espacos(s, ref i);
                if (i < s.Length && s[i] == '}') { i++; return d; }
                while (true)
                {
                    Espacos(s, ref i);
                    string k = Texto(s, ref i);
                    Espacos(s, ref i);
                    Esperar(s, ref i, ':');
                    d[k] = Valor(s, ref i);
                    Espacos(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    Esperar(s, ref i, '}');
                    return d;
                }
            }
            if (c == '[')
            {
                var l = new List<object>();
                i++;
                Espacos(s, ref i);
                if (i < s.Length && s[i] == ']') { i++; return l; }
                while (true)
                {
                    l.Add(Valor(s, ref i));
                    Espacos(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    Esperar(s, ref i, ']');
                    return l;
                }
            }
            if (c == '"') return Texto(s, ref i);
            if (Palavra(s, ref i, "true")) return true;
            if (Palavra(s, ref i, "false")) return false;
            if (Palavra(s, ref i, "null")) return null;
            int ini = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            if (i == ini) throw new FormatException("valor desconhecido");
            return double.Parse(s.Substring(ini, i - ini), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        static string Texto(string s, ref int i)
        {
            Esperar(s, ref i, '"');
            var sb = new StringBuilder();
            while (true)
            {
                if (i >= s.Length) throw new FormatException("texto sem fim");
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= s.Length) throw new FormatException("texto sem fim");
                char e = s[i++];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u':
                        if (i + 4 > s.Length) throw new FormatException("texto sem fim");
                        sb.Append((char)Convert.ToInt32(s.Substring(i, 4), 16));
                        i += 4;
                        break;
                    default: sb.Append(e); break; // \" \\ \/
                }
            }
        }
    }

    // Grafico de linha com preenchimento em degrade (historico do ultimo minuto)
    class Grafico
    {
        public readonly Canvas Area;
        readonly System.Windows.Shapes.Polygon fundo;
        readonly System.Windows.Shapes.Polyline linha;
        readonly double largura, altura;

        public Grafico(Color cor, double largura, double altura)
        {
            this.largura = largura;
            this.altura = altura;
            var degrade = new LinearGradientBrush(Color.FromArgb(0x80, cor.R, cor.G, cor.B), Color.FromArgb(0x00, cor.R, cor.G, cor.B), 90);
            degrade.Freeze();
            var traco = new SolidColorBrush(cor);
            traco.Freeze();
            fundo = new System.Windows.Shapes.Polygon { Fill = degrade };
            linha = new System.Windows.Shapes.Polyline { Stroke = traco, StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
            Area = new Canvas { Width = largura, Height = altura, ClipToBounds = true, VerticalAlignment = VerticalAlignment.Bottom };
            Area.Children.Add(fundo);
            Area.Children.Add(linha);
        }

        public void Desenhar(List<double> h, int capacidade, double maximo)
        {
            if (h.Count == 0) return;
            var pts = new PointCollection(h.Count);
            double passo = largura / (capacidade - 1);
            double x0 = largura - passo * (h.Count - 1);
            for (int i = 0; i < h.Count; i++)
            {
                double y = altura - 1.5 - Math.Min(1, h[i] / Math.Max(maximo, 0.0001)) * (altura - 4);
                pts.Add(new Point(x0 + i * passo, y));
            }
            var area = new PointCollection(pts);
            area.Add(new Point(largura, altura));
            area.Add(new Point(x0, altura));
            pts.Freeze();
            area.Freeze();
            linha.Points = pts;
            fundo.Points = area;
        }
    }

    // ------------------------------------------------------------------ Widgets da area de trabalho
    class WidgetsJanela
    {
        const double Pequeno = 170, Espaco = 14, AlturaGrafico = 42;
        const int Historico = 60;
        readonly ShellMac shell;
        readonly Tema tema;
        readonly Sensores sensores = new Sensores();
        public Window Janela;
        IntPtr hwnd;

        readonly List<double> histCpu = new List<double>(), histMem = new List<double>(), histGpu = new List<double>(),
                              histDisco = new List<double>(), histDown = new List<double>(), histUp = new List<double>();
        TextBlock cpuValor, cpuSub, memValor, memSub, gpuValor, gpuSub, discoValor, discoSub, downValor, upValor;
        Grafico grafCpu, grafMem, grafGpu, grafDisco, grafDown, grafUp;
        int pulos;
        System.Windows.Shapes.Path arcoMem;

        static readonly Color CAzul = Color.FromRgb(0x0A, 0x84, 0xFF), CVerde = Color.FromRgb(0x30, 0xD1, 0x58),
                              CLaranja = Color.FromRgb(0xFF, 0x9F, 0x0A), CRoxo = Color.FromRgb(0xBF, 0x5A, 0xF2),
                              CCiano = Color.FromRgb(0x64, 0xD2, 0xFF), CRosa = Color.FromRgb(0xFF, 0x6B, 0x8A);
        static readonly SolidColorBrush Alerta = Pincel(Color.FromRgb(0xFF, 0x9F, 0x0A)), Critico = Pincel(Color.FromRgb(0xFF, 0x45, 0x3A));

        static SolidColorBrush Pincel(Color c)
        {
            var x = new SolidColorBrush(c);
            x.Freeze();
            return x;
        }

        string ArquivoPosicao { get { return Path.Combine(Programa.Pasta, "widgets_posicao.txt"); } }

        public WidgetsJanela(ShellMac shell, Tema tema)
        {
            this.shell = shell;
            this.tema = tema;
            Janela = JanelaUtil.Nova("MacShell Widgets", Brushes.Transparent);
            Janela.Topmost = false;
            Janela.SizeToContent = SizeToContent.WidthAndHeight;

            var grade = new Grid();
            for (int i = 0; i < 2; i++) grade.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            for (int i = 0; i < 3; i++) grade.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            grafCpu = new Grafico(CAzul, Pequeno - 32, AlturaGrafico);
            grafMem = new Grafico(CRoxo, Pequeno - 32, AlturaGrafico);
            grafGpu = new Grafico(CVerde, Pequeno - 32, AlturaGrafico);
            grafDisco = new Grafico(CLaranja, Pequeno - 32, AlturaGrafico);
            grafDown = new Grafico(CCiano, Pequeno * 2 + Espaco - 32, 48);
            grafUp = new Grafico(CRosa, Pequeno * 2 + Espaco - 32, 48);

            Colocar(grade, CartaoSimples("CPU", CAzul, grafCpu, null, out cpuValor, out cpuSub), 0, 0, 1);
            Colocar(grade, CartaoSimples("MEMÓRIA", CRoxo, grafMem, AnelMemoria(), out memValor, out memSub), 0, 1, 1);
            Colocar(grade, CartaoSimples("GPU", CVerde, grafGpu, null, out gpuValor, out gpuSub), 1, 0, 1);
            Colocar(grade, CartaoSimples("DISCO", CLaranja, grafDisco, null, out discoValor, out discoSub), 1, 1, 1);
            Colocar(grade, CartaoRede(), 2, 0, 2);
            discoSub.Text = "Tempo ativo";

            grade.Background = Brushes.Transparent;
            grade.MouseLeftButtonDown += (s, e) =>
            {
                // Arrastar move os widgets; um clique simples abre o Gerenciador de Tarefas
                double l = Janela.Left, t = Janela.Top;
                try { Janela.DragMove(); } catch { }
                if (Math.Abs(Janela.Left - l) > 3 || Math.Abs(Janela.Top - t) > 3) SalvarPosicao();
                else Abrir.Executar("taskmgr.exe");
            };
            grade.MouseRightButtonUp += (s, e) =>
            {
                e.Handled = true;
                var cm = new ContextMenu();
                cm.Items.Add(ShellMac.Mi("Abrir o Gerenciador de Tarefas", () => Abrir.Executar("taskmgr.exe")));
                cm.Items.Add(ShellMac.Mi("Voltar os widgets para o canto", () => { try { File.Delete(ArquivoPosicao); } catch { } Posicionar(); }));
                cm.Items.Add(new Separator());
                shell.AdicionarMenuGeral(cm);
                cm.PlacementTarget = grade;
                cm.Placement = PlacementMode.MousePoint;
                cm.IsOpen = true;
            };
            grade.ToolTip = "Clique para abrir o Gerenciador de Tarefas. Arraste para mover.";
            ToolTipService.SetInitialShowDelay(grade, 1200);
            Janela.Content = grade;
        }

        static void Colocar(Grid g, UIElement e, int linha, int coluna, int colunas)
        {
            Grid.SetRow(e, linha);
            Grid.SetColumn(e, coluna);
            Grid.SetColumnSpan(e, colunas);
            g.Children.Add(e);
        }

        Border Cartao(double largura, UIElement conteudo)
        {
            return new Border
            {
                Width = largura,
                Height = Pequeno,
                CornerRadius = new CornerRadius(22),
                Background = tema.FundoWidget,
                BorderBrush = tema.Borda,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16, 14, 16, 12),
                Margin = new Thickness(0, 0, Espaco, Espaco),
                Child = conteudo
            };
        }

        static TextBlock Rotulo(string texto, Color cor)
        {
            return new TextBlock
            {
                Text = texto,
                FontFamily = Estilo.Fonte,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = Pincel(cor)
            };
        }

        TextBlock Numero(double tamanho)
        {
            var tb = new TextBlock
            {
                FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
                FontSize = tamanho,
                FontWeight = FontWeights.SemiBold,
                Foreground = tema.Texto
            };
            // Algarismos de largura fixa: o numero nao "pula" a cada atualizacao
            System.Windows.Documents.Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular);
            return tb;
        }

        TextBlock Secundario()
        {
            var tb = new TextBlock { FontFamily = Estilo.Fonte, FontSize = 12, Foreground = tema.TextoFraco, TextTrimming = TextTrimming.CharacterEllipsis };
            System.Windows.Documents.Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular);
            return tb;
        }

        // Todos os cartoes pequenos seguem o mesmo molde: rotulo, numero grande, linha de detalhe e grafico
        UIElement CartaoSimples(string titulo, Color cor, Grafico grafico, UIElement extra, out TextBlock valor, out TextBlock sub)
        {
            var p = new DockPanel { LastChildFill = false };
            var topo = new StackPanel();
            topo.Children.Add(Rotulo(titulo, cor));
            var linhaNumero = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 2, 0, 0) };
            if (extra != null)
            {
                DockPanel.SetDock(extra, Dock.Right);
                linhaNumero.Children.Add(extra);
            }
            valor = Numero(36);
            linhaNumero.Children.Add(valor);
            topo.Children.Add(linhaNumero);
            sub = Secundario();
            topo.Children.Add(sub);
            DockPanel.SetDock(topo, Dock.Top);
            p.Children.Add(topo);
            DockPanel.SetDock(grafico.Area, Dock.Bottom);
            p.Children.Add(grafico.Area);
            return Cartao(Pequeno, p);
        }

        UIElement AnelMemoria()
        {
            var anel = new Grid { Width = 36, Height = 36, VerticalAlignment = VerticalAlignment.Center };
            anel.Children.Add(new System.Windows.Shapes.Ellipse { Stroke = tema.Borda, StrokeThickness = 5 });
            arcoMem = new System.Windows.Shapes.Path
            {
                Stroke = Pincel(CRoxo),
                StrokeThickness = 5,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Margin = new Thickness(2.5)
            };
            anel.Children.Add(arcoMem);
            return anel;
        }

        UIElement CartaoRede()
        {
            var p = new DockPanel { LastChildFill = false };
            var rot = Rotulo("REDE", CCiano);
            DockPanel.SetDock(rot, Dock.Top);
            p.Children.Add(rot);

            var colunas = new Grid { Margin = new Thickness(0, 2, 0, 0) };
            colunas.ColumnDefinitions.Add(new ColumnDefinition());
            colunas.ColumnDefinitions.Add(new ColumnDefinition());
            var baixa = new StackPanel();
            downValor = Numero(28);
            baixa.Children.Add(downValor);
            baixa.Children.Add(Legenda("\u2193 Download", CCiano));
            var sobe = new StackPanel();
            upValor = Numero(28);
            sobe.Children.Add(upValor);
            sobe.Children.Add(Legenda("\u2191 Upload", CRosa));
            Grid.SetColumn(sobe, 1);
            colunas.Children.Add(baixa);
            colunas.Children.Add(sobe);
            DockPanel.SetDock(colunas, Dock.Top);
            p.Children.Add(colunas);

            var graficos = new Grid { VerticalAlignment = VerticalAlignment.Bottom };
            graficos.Children.Add(grafDown.Area);
            graficos.Children.Add(grafUp.Area);
            DockPanel.SetDock(graficos, Dock.Bottom);
            p.Children.Add(graficos);
            return Cartao(Pequeno * 2 + Espaco, p);
        }

        TextBlock Legenda(string texto, Color cor)
        {
            return new TextBlock { Text = texto, FontFamily = Estilo.Fonte, FontSize = 12, Foreground = Pincel(cor) };
        }

        public void Mostrar()
        {
            JanelaUtil.SemAtivacao(Janela);
            hwnd = JanelaUtil.Handle(Janela);
            HwndSource.FromHwnd(hwnd).AddHook(WndProc);
            Atualizar();
            Janela.Show();
            Posicionar();
            Native.SetWindowPos(hwnd, (IntPtr)1, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // HWND_BOTTOM
        }

        public void Posicionar()
        {
            Janela.UpdateLayout();
            double l, t;
            if (!LerPosicao(out l, out t))
            {
                var area = SystemParameters.WorkArea;
                l = area.Right - Janela.ActualWidth - 10;
                t = area.Top + 24;
            }
            // Se a posicao salva ficou fora das telas (monitor desligado), volta para o canto
            double esc = JanelaUtil.Escala(Janela);
            int cx = (int)((l + Janela.ActualWidth / 2) * esc), cy = (int)((t + 40) * esc);
            bool dentro = Tela.Listar().Any(m => cx >= m.Trabalho.left && cx < m.Trabalho.right && cy >= m.Trabalho.top && cy < m.Trabalho.bottom);
            if (!dentro)
            {
                var area = SystemParameters.WorkArea;
                l = area.Right - Janela.ActualWidth - 10;
                t = area.Top + 24;
            }
            Janela.Left = l;
            Janela.Top = t;
        }

        bool LerPosicao(out double l, out double t)
        {
            l = t = 0;
            try
            {
                if (!File.Exists(ArquivoPosicao)) return false;
                var p = File.ReadAllText(ArquivoPosicao).Split(';');
                return p.Length == 2 &&
                       double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out l) &&
                       double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out t);
            }
            catch { return false; }
        }

        void SalvarPosicao()
        {
            try { File.WriteAllText(ArquivoPosicao, Janela.Left.ToString(CultureInfo.InvariantCulture) + ";" + Janela.Top.ToString(CultureInfo.InvariantCulture)); }
            catch { }
        }

        // Mantem os widgets sempre no fundo, junto da area de trabalho
        IntPtr WndProc(IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == 0x0046) // WM_WINDOWPOSCHANGING
            {
                var wp = (Native.WINDOWPOS)Marshal.PtrToStructure(lParam, typeof(Native.WINDOWPOS));
                if ((wp.flags & 0x0004) == 0) // sem SWP_NOZORDER
                {
                    wp.hwndInsertAfter = (IntPtr)1;
                    Marshal.StructureToPtr(wp, lParam, false);
                }
            }
            return IntPtr.Zero;
        }

        static void Guardar(List<double> h, double v)
        {
            h.Add(v);
            while (h.Count > Historico) h.RemoveAt(0);
        }

        // Sempre em KB/s ou MB/s, para o numero nao trocar de unidade o tempo todo
        static string Taxa(double bytesPorSeg)
        {
            double kb = bytesPorSeg / 1024;
            if (kb >= 1000) return (kb / 1024).ToString("0.0", Estilo.PtBr) + " MB/s";
            return kb.ToString("0", Estilo.PtBr) + " KB/s";
        }

        static Geometry Arco(double pct, double raio)
        {
            pct = Math.Max(0.001, Math.Min(99.999, pct));
            double ang = pct / 100 * 2 * Math.PI;
            var c = new Point(raio, raio);
            var ini = new Point(c.X, c.Y - raio);
            var fim = new Point(c.X + raio * Math.Sin(ang), c.Y - raio * Math.Cos(ang));
            var fig = new PathFigure { StartPoint = ini };
            fig.Segments.Add(new ArcSegment(fim, new Size(raio, raio), 0, pct > 50, SweepDirection.Clockwise, true));
            var g = new PathGeometry();
            g.Figures.Add(fig);
            g.Freeze();
            return g;
        }

        // Laranja acima de 80%, vermelho acima de 95%
        Brush CorCarga(double pct)
        {
            if (pct >= 95) return Critico;
            if (pct >= 80) return Alerta;
            return tema.Texto;
        }

        public void Atualizar()
        {
            // Com o PerfilCerto aberto, a placa NVIDIA e as temperaturas vem dele (ele ja mede tudo isso)
            var pc = CanalPerfilCerto.Atual;
            // Durante um teste ou troca de perfil do PerfilCerto, atualiza a cada 6 s para nao atrapalhar a medicao
            if (pc != null && pc.Ocupado && ++pulos % 3 != 0) return;
            bool nvidiaPeloPerfilCerto = pc != null && pc.GpuEstado == "ligada" && pc.GpuUso.HasValue;
            sensores.Ler(!nvidiaPeloPerfilCerto);
            var pt = Estilo.PtBr;
            var s = sensores;

            cpuValor.Text = s.Cpu.ToString("0", pt) + "%";
            cpuValor.Foreground = CorCarga(s.Cpu);
            string ghz = s.CpuGHz > 0 ? s.CpuGHz.ToString("0.00", pt) + " GHz" : "";
            if (pc != null && pc.CpuTemp.HasValue) ghz = pc.CpuTemp.Value.ToString("0", pt) + " \u00B0C" + (ghz.Length > 0 ? " \u00B7 " + ghz : "");
            cpuSub.Text = ghz;
            Guardar(histCpu, s.Cpu);
            grafCpu.Desenhar(histCpu, Historico, 100);

            memValor.Text = s.MemPct.ToString("0", pt) + "%";
            memValor.Foreground = CorCarga(s.MemPct);
            memSub.Text = s.MemUsadaGB.ToString("0.0", pt) + " de " + s.MemTotalGB.ToString("0.0", pt) + " GB";
            arcoMem.Data = Arco(s.MemPct, 15.5);
            Guardar(histMem, s.MemPct);
            grafMem.Desenhar(histMem, Historico, 100);

            double gpu = s.Gpu;
            if (nvidiaPeloPerfilCerto)
            {
                gpu = pc.GpuUso.Value;
                string sub = pc.GpuTemp.HasValue ? pc.GpuTemp.Value.ToString("0", pt) + " \u00B0C" : "NVIDIA";
                if (pc.VramMb.HasValue && pc.VramTotalMb.HasValue)
                    sub += " \u00B7 " + (pc.VramMb.Value / 1024).ToString("0.0", pt) + " de " + (pc.VramTotalMb.Value / 1024).ToString("0", pt) + " GB";
                gpuSub.Text = sub;
            }
            else if (pc != null && pc.GpuEstado == "desligada") gpuSub.Text = "NVIDIA desligada (Eco)";
            else if (s.VramTotalGB > 0 && s.VramUsadaGB < 0.05) gpuSub.Text = "NVIDIA em repouso";
            else if (s.VramTotalGB > 0) gpuSub.Text = "VRAM " + s.VramUsadaGB.ToString("0.0", pt) + " de " + s.VramTotalGB.ToString("0", pt) + " GB";
            else gpuSub.Text = "VRAM " + s.VramUsadaGB.ToString("0.0", pt) + " GB";
            gpuValor.Text = gpu.ToString("0", pt) + "%";
            gpuValor.Foreground = CorCarga(gpu);
            Guardar(histGpu, gpu);
            grafGpu.Desenhar(histGpu, Historico, 100);

            discoValor.Text = s.Disco.ToString("0", pt) + "%";
            discoValor.Foreground = CorCarga(s.Disco);
            Guardar(histDisco, s.Disco);
            grafDisco.Desenhar(histDisco, Historico, 100);

            downValor.Text = Taxa(s.RedeDown);
            upValor.Text = Taxa(s.RedeUp);
            Guardar(histDown, s.RedeDown);
            Guardar(histUp, s.RedeUp);
            double maxRede = Math.Max(65536, Math.Max(histDown.Max(), histUp.Max()));
            grafDown.Desenhar(histDown, Historico, maxRede);
            grafUp.Desenhar(histUp, Historico, maxRede);
        }

        public void Visivel(bool v)
        {
            if (v) Janela.Show(); else Janela.Hide();
        }

        public void Fechar() { sensores.Fechar(); }
    }

    // ------------------------------------------------------------------ Lista de apps instalados (busca e menu de apps)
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

    // ------------------------------------------------------------------ Menu de apps (janela)
    class MenuApps
    {
        class ItemApp
        {
            public AppIndexado App;
            public Border Visual;
            public Border CaixaIcone;
            public bool IconeCarregado;
        }

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int atributo, ref int valor, int tamanho);

        const double TamIcone = 56, LarguraItem = 122, LarguraJanela = 720, AlturaJanela = 600;
        readonly ShellMac shell;
        readonly Tema tema;
        Window Janela;
        TextBox caixa;
        TextBlock dica, vazio;
        Border pilula;
        WrapPanel grade;
        ScrollViewer rolagem;
        FrameworkElement conteudo;
        readonly List<ItemApp> itens = new List<ItemApp>();
        List<ItemApp> visiveis = new List<ItemApp>();
        DateTime montadoEm = DateTime.MinValue;
        int proximoIcone, sel = -1;
        Brush pincelSelecao;

        public MenuApps(ShellMac shell, Tema tema)
        {
            this.shell = shell;
            this.tema = tema;
        }

        // Prepara a janela, a lista e os icones alguns segundos depois de o MacShell abrir,
        // para o menu aparecer na hora quando voce chamar
        public void Preaquecer()
        {
            if (Janela == null) Criar();
            if (IndiceApps.Lista.Count == 0) IndiceApps.Atualizar(false, Remontar);
            Remontar();
        }

        void Criar()
        {
            bool escuro = ((SolidColorBrush)tema.Texto).Color.R > 128;
            var fundo = new SolidColorBrush(escuro ? Color.FromRgb(0x22, 0x22, 0x25) : Color.FromRgb(0xF6, 0xF6, 0xF8));
            fundo.Freeze();
            var sb = new SolidColorBrush(escuro ? Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x30, 0x00, 0x00, 0x00));
            sb.Freeze();
            pincelSelecao = sb;

            // Janela normal (sem transparencia): o Windows desenha direto na placa de video
            Janela = new Window
            {
                Title = "MacShell Apps",
                WindowStyle = WindowStyle.None,
                AllowsTransparency = false,
                Background = fundo,
                Topmost = true,
                ShowInTaskbar = false,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Width = LarguraJanela,
                Height = AlturaJanela,
                UseLayoutRounding = true
            };
            TextOptions.SetTextFormattingMode(Janela, TextFormattingMode.Display);

            var borda = new Border { BorderBrush = tema.Borda, BorderThickness = new Thickness(1) };
            var raiz = new DockPanel { Background = Brushes.Transparent };

            pilula = new Border
            {
                Height = 36,
                CornerRadius = new CornerRadius(18),
                Background = tema.Destaque,
                BorderBrush = tema.Borda,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(24, 22, 24, 14)
            };
            var areaBusca = new Grid();
            areaBusca.Children.Add(new TextBlock
            {
                Text = "\uE721",
                FontFamily = Estilo.FonteIcones,
                FontSize = 14,
                Foreground = tema.TextoFraco,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(14, 0, 0, 0),
                IsHitTestVisible = false
            });
            dica = new TextBlock
            {
                Text = "Buscar apps",
                FontFamily = Estilo.Fonte,
                FontSize = 14,
                Foreground = tema.TextoFraco,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(40, 0, 0, 0),
                IsHitTestVisible = false
            };
            caixa = new TextBox
            {
                FontFamily = Estilo.Fonte,
                FontSize = 14,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = tema.Texto,
                CaretBrush = tema.Texto,
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(36, 0, 14, 0)
            };
            areaBusca.Children.Add(dica);
            areaBusca.Children.Add(caixa);
            pilula.Child = areaBusca;
            DockPanel.SetDock(pilula, Dock.Top);
            raiz.Children.Add(pilula);

            var areaGrade = new Grid();
            // Grade centralizada e sem a barra de rolagem clara do Windows (a roda do mouse continua rolando)
            grade = new WrapPanel { Margin = new Thickness(18, 0, 18, 18), HorizontalAlignment = HorizontalAlignment.Center };
            rolagem = new ScrollViewer
            {
                Content = grade,
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false,
                Background = Brushes.Transparent
            };
            vazio = new TextBlock
            {
                Text = "Nenhum app encontrado",
                FontFamily = Estilo.Fonte,
                FontSize = 14,
                Foreground = tema.TextoFraco,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 60, 0, 0),
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };
            areaGrade.Children.Add(rolagem);
            areaGrade.Children.Add(vazio);
            raiz.Children.Add(areaGrade);
            borda.Child = raiz;
            conteudo = raiz;

            raiz.MouseRightButtonUp += (s, e) =>
            {
                if (!NoFundo(e.OriginalSource as DependencyObject)) return;
                e.Handled = true;
                int n = IndiceApps.QuantidadeOcultos();
                if (n == 0) return;
                var cm = new ContextMenu();
                cm.Items.Add(ShellMac.Mi("Mostrar apps ocultos (" + n + ")", () =>
                {
                    IndiceApps.MostrarOcultos();
                    IndiceApps.Atualizar(true, Remontar);
                }));
                cm.PlacementTarget = raiz;
                cm.Placement = PlacementMode.MousePoint;
                cm.IsOpen = true;
            };

            caixa.TextChanged += (s, e) => Filtrar();
            Janela.PreviewKeyDown += AoTeclar;
            Janela.Deactivated += (s, e) => Esconder();
            Janela.Content = borda;

            // Cantos arredondados do Windows 11 (desenhados pelo proprio sistema)
            IntPtr h = new WindowInteropHelper(Janela).EnsureHandle();
            try { int canto = 2; DwmSetWindowAttribute(h, 33, ref canto, 4); } catch { } // DWMWA_WINDOW_CORNER_PREFERENCE = ROUND
            if (escuro) { try { int sim = 1; DwmSetWindowAttribute(h, 20, ref sim, 4); } catch { } } // modo escuro da borda
        }

        bool NoFundo(DependencyObject d)
        {
            while (d != null)
            {
                if (d == pilula || d is ScrollBar) return false;
                var b = d as Border;
                if (b != null && b.Tag is ItemApp) return false;
                d = VisualTreeHelper.GetParent(d);
            }
            return true;
        }

        void AoTeclar(object s, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (caixa.Text.Length > 0) caixa.Text = "";
                else Esconder();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                if (sel >= 0 && sel < visiveis.Count) Abrir(visiveis[sel].App);
                else if (visiveis.Count > 0) Abrir(visiveis[0].App);
                e.Handled = true;
            }
            else if (e.Key == Key.Left || e.Key == Key.Right || e.Key == Key.Up || e.Key == Key.Down)
            {
                if (visiveis.Count == 0) return;
                int colunas = Math.Max(1, (int)(grade.ActualWidth / LarguraItem));
                int passo = e.Key == Key.Left ? -1 : e.Key == Key.Right ? 1 : e.Key == Key.Up ? -colunas : colunas;
                int novo = sel < 0 ? 0 : sel + passo;
                Selecionar(Math.Max(0, Math.Min(visiveis.Count - 1, novo)));
                e.Handled = true;
            }
        }

        void Selecionar(int i)
        {
            if (sel >= 0 && sel < visiveis.Count) visiveis[sel].Visual.Background = Brushes.Transparent;
            sel = i;
            if (sel >= 0 && sel < visiveis.Count)
            {
                visiveis[sel].Visual.Background = pincelSelecao;
                visiveis[sel].Visual.BringIntoView();
            }
        }

        bool Selecionado(ItemApp it)
        {
            return sel >= 0 && sel < visiveis.Count && visiveis[sel] == it;
        }

        // So reconstroi a grade quando a lista de apps mudou de verdade
        void Montar()
        {
            if (montadoEm == IndiceApps.Em && itens.Count > 0) return;
            montadoEm = IndiceApps.Em;
            grade.Children.Clear();
            itens.Clear();
            foreach (var app in IndiceApps.Lista)
            {
                var item = new ItemApp { App = app };
                var img = Icones.EmCache(app.Caminho, 64);
                if (img != null)
                {
                    item.CaixaIcone = new Border { Width = TamIcone, Height = TamIcone, Child = ImagemIcone(img) };
                    item.IconeCarregado = true;
                }
                else item.CaixaIcone = new Border { Width = TamIcone, Height = TamIcone, Child = Icones.Letra(app.Nome, TamIcone) };

                var nome = new TextBlock
                {
                    Text = app.Nome,
                    FontFamily = Estilo.Fonte,
                    FontSize = 12,
                    Foreground = tema.Texto,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxHeight = 32,
                    Margin = new Thickness(0, 6, 0, 0)
                };
                var pilha = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                pilha.Children.Add(item.CaixaIcone);
                pilha.Children.Add(nome);
                var visual = new Border
                {
                    Tag = item,
                    Width = LarguraItem - 8,
                    Height = 112,
                    Margin = new Thickness(4),
                    Padding = new Thickness(6, 10, 6, 6),
                    CornerRadius = new CornerRadius(12),
                    Background = Brushes.Transparent,
                    Child = pilha
                };
                var it = item;
                visual.MouseEnter += (s, e) => { if (!Selecionado(it)) visual.Background = tema.Destaque; };
                visual.MouseLeave += (s, e) => { if (!Selecionado(it)) visual.Background = Brushes.Transparent; };
                visual.MouseLeftButtonUp += (s, e) => { e.Handled = true; Abrir(app); };
                visual.MouseRightButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    var cm = new ContextMenu();
                    cm.Items.Add(ShellMac.Mi("Abrir", () => Abrir(app)));
                    cm.Items.Add(ShellMac.Mi("Manter no Dock", () => { DockArquivo.Adicionar(app.Nome, app.Caminho); shell.RecarregarDock(); }));
                    cm.Items.Add(new Separator());
                    cm.Items.Add(ShellMac.Mi("Ocultar do menu", () =>
                    {
                        IndiceApps.Ocultar(app.Nome);
                        itens.Remove(it);
                        grade.Children.Remove(visual);
                        visiveis.Remove(it);
                        sel = -1;
                    }));
                    cm.PlacementTarget = visual;
                    cm.Placement = PlacementMode.MousePoint;
                    cm.IsOpen = true;
                };
                item.Visual = visual;
                itens.Add(item);
                grade.Children.Add(visual);
            }
            proximoIcone = 0;
        }

        // Grade nova quando a lista de apps muda, e os icones carregam aos poucos
        void Remontar()
        {
            if (Janela == null) return;
            Montar();
            Filtrar();
            Janela.Dispatcher.BeginInvoke(new Action(CarregarIcones), DispatcherPriority.ApplicationIdle);
        }

        Image ImagemIcone(ImageSource img)
        {
            var im = new Image { Source = img, Width = TamIcone, Height = TamIcone };
            RenderOptions.SetBitmapScalingMode(im, BitmapScalingMode.HighQuality);
            return im;
        }

        // Icones carregam aos poucos quando o PC esta ocioso, com o menu aberto ou nao
        void CarregarIcones()
        {
            int fim = Math.Min(itens.Count, proximoIcone + 8);
            for (; proximoIcone < fim; proximoIcone++)
            {
                var it = itens[proximoIcone];
                if (it.IconeCarregado) continue;
                it.IconeCarregado = true;
                var img = Icones.Obter(it.App.Caminho, 64);
                if (img != null) it.CaixaIcone.Child = ImagemIcone(img);
            }
            if (proximoIcone < itens.Count)
                Janela.Dispatcher.BeginInvoke(new Action(CarregarIcones), DispatcherPriority.ApplicationIdle);
        }

        void Filtrar()
        {
            string q = IndiceApps.SemAcento(caixa.Text.Trim());
            dica.Visibility = caixa.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (sel >= 0 && sel < visiveis.Count) visiveis[sel].Visual.Background = Brushes.Transparent;
            sel = -1;
            visiveis = new List<ItemApp>();
            foreach (var it in itens)
            {
                bool ok = q.Length == 0 || it.App.NomeBusca.Contains(q);
                it.Visual.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
                if (ok) visiveis.Add(it);
            }
            vazio.Visibility = visiveis.Count == 0 && q.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            rolagem.ScrollToTop();
            if (q.Length > 0 && visiveis.Count > 0) Selecionar(0);
        }

        void Abrir(AppIndexado app)
        {
            Esconder();
            MacShell.Abrir.Executar(app.Caminho);
        }

        public void Alternar(IntPtr monitor)
        {
            if (Janela != null && Janela.IsVisible) Esconder(); else Mostrar(monitor);
        }

        void Mostrar(IntPtr monitor)
        {
            if (Janela == null) Preaquecer();
            caixa.Text = "";
            Filtrar();

            // Centraliza no monitor onde voce clicou, no tamanho certo para a escala dele
            double esc = JanelaUtil.Escala(Janela);
            double fator = Native.FatorDoMonitor(monitor, esc);
            Janela.Width = LarguraJanela * fator;
            Janela.Height = AlturaJanela * fator;
            conteudo.LayoutTransform = Math.Abs(fator - 1) > 0.01 ? new ScaleTransform(fator, fator) : null;
            var mi = new Native.MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO));
            if (monitor != IntPtr.Zero && Native.GetMonitorInfo(monitor, ref mi))
            {
                var w = mi.rcWork;
                Janela.Left = (w.left + (w.right - w.left - LarguraJanela * fator * esc) / 2) / esc;
                Janela.Top = (w.top + (w.bottom - w.top - AlturaJanela * fator * esc) / 2) / esc;
            }
            else
            {
                var area = SystemParameters.WorkArea;
                Janela.Left = area.Left + (area.Width - LarguraJanela) / 2;
                Janela.Top = area.Top + (area.Height - AlturaJanela) / 2;
            }
            conteudo.Opacity = 0;
            Janela.Show();
            Janela.Activate();
            Native.SetForegroundWindow(new WindowInteropHelper(Janela).Handle);
            caixa.Focus();
            Keyboard.Focus(caixa);
            conteudo.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(110)));

            // Confere se instalou ou removeu apps, sem atrasar a abertura
            IndiceApps.AtualizarSeVelho(10, Remontar);
            Janela.Dispatcher.BeginInvoke(new Action(CarregarIcones), DispatcherPriority.ApplicationIdle);
        }

        void Esconder()
        {
            if (Janela != null && Janela.IsVisible) Janela.Hide();
        }
    }

    // ------------------------------------------------------------------ Energia (menu do ⌘)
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

    // Janela de confirmacao no estilo do Mac, com contagem regressiva
    static class Confirmacao
    {
        static Window aberta;

        public static void Perguntar(Tema tema, string pergunta, string aviso, string textoBotao, Action confirmar)
        {
            if (aberta != null) { aberta.Activate(); return; }
            int segundos = 60;
            var w = new Window
            {
                Title = "MacShell",
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                Topmost = true,
                ShowInTaskbar = false,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = 0,
                Top = 0,
                Width = SystemParameters.PrimaryScreenWidth,
                Height = SystemParameters.PrimaryScreenHeight
            };
            var escurecer = new SolidColorBrush(Color.FromArgb(0x73, 0, 0, 0));
            escurecer.Freeze();
            var abertaEm = DateTime.Now;
            TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);

            var cartao = new Border
            {
                Width = 380,
                CornerRadius = new CornerRadius(16),
                Background = tema.FundoBusca,
                BorderBrush = tema.Borda,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(24, 22, 24, 18),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Effect = new DropShadowEffect { BlurRadius = 30, ShadowDepth = 6, Opacity = 0.4, Color = Colors.Black }
            };
            var pilha = new StackPanel();
            pilha.Children.Add(new TextBlock
            {
                Text = "\uE7E8",
                FontFamily = Estilo.FonteIcones,
                FontSize = 30,
                Foreground = tema.Texto,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 12)
            });
            pilha.Children.Add(new TextBlock
            {
                Text = pergunta,
                FontFamily = Estilo.Fonte,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = tema.Texto,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center
            });
            var txtAviso = new TextBlock
            {
                FontFamily = Estilo.Fonte,
                FontSize = 12.5,
                Foreground = tema.TextoFraco,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 6, 0, 18)
            };
            Action atualizarAviso = () => txtAviso.Text = aviso + " em " + segundos + " s";
            atualizarAviso();
            pilha.Children.Add(txtAviso);

            var botoes = new Grid();
            botoes.ColumnDefinitions.Add(new ColumnDefinition());
            botoes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            botoes.ColumnDefinitions.Add(new ColumnDefinition());
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };

            Action fechar = () => { timer.Stop(); w.Close(); };
            Action ok = () => { fechar(); confirmar(); };

            var cancelar = Botao("Cancelar", tema.Destaque, tema.Texto, fechar);
            var principal = Botao(textoBotao, tema.Selecao, Brushes.White, ok);
            Grid.SetColumn(principal, 2);
            botoes.Children.Add(cancelar);
            botoes.Children.Add(principal);
            pilha.Children.Add(botoes);
            cartao.Child = pilha;
            w.Content = new Grid { Background = escurecer, Children = { cartao } };

            timer.Tick += (s, e) =>
            {
                segundos--;
                if (segundos <= 0) ok();
                else atualizarAviso();
            };
            w.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { e.Handled = true; fechar(); }
                // O Enter so vale depois de 1 segundo, para nao confirmar sem querer
                else if (e.Key == Key.Enter) { e.Handled = true; if ((DateTime.Now - abertaEm).TotalSeconds >= 1) ok(); }
            };
            w.Closed += (s, e) => { timer.Stop(); aberta = null; };
            aberta = w;
            // Escurece o monitor onde esta o mouse, com o cartao no tamanho certo para a escala dele
            IntPtr monitor = Native.MonitorDoMouse();
            var mi = new Native.MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO));
            if (monitor != IntPtr.Zero && Native.GetMonitorInfo(monitor, ref mi))
            {
                double esc = JanelaUtil.Escala(w);
                double fator = Native.FatorDoMonitor(monitor, esc);
                var r = mi.rcMonitor;
                w.Left = r.left / esc;
                w.Top = r.top / esc;
                w.Width = (r.right - r.left) / esc;
                w.Height = (r.bottom - r.top) / esc;
                if (Math.Abs(fator - 1) > 0.01) cartao.LayoutTransform = new ScaleTransform(fator, fator);
            }
            w.Show();
            w.Activate();
            timer.Start();
        }

        static Border Botao(string texto, Brush fundo, Brush cor, Action clique)
        {
            var b = new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = fundo,
                Padding = new Thickness(0, 8, 0, 8),
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = texto,
                    FontFamily = Estilo.Fonte,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = cor,
                    HorizontalAlignment = HorizontalAlignment.Center
                }
            };
            b.MouseEnter += (s, e) => b.Opacity = 0.85;
            b.MouseLeave += (s, e) => b.Opacity = 1;
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; clique(); };
            return b;
        }
    }

    // ------------------------------------------------------------------ Busca (Alt+Espaco)
    class Busca
    {
        class Resultado
        {
            public string Titulo, Sub, Caminho, Glifo;
            public bool GlifoEhTexto, PodeFixar;
            public Action Acao;
        }

        const int ID_ATALHO = 0x4D41;
        const double LarguraJanela = 720;
        readonly ShellMac shell;
        FrameworkElement conteudoBusca;
        readonly Tema tema;
        Window Janela;
        TextBox caixa;
        TextBlock dica;
        StackPanel painel;
        IntPtr hwnd;
        bool atalhoRegistrado;
        List<Resultado> resultados = new List<Resultado>();
        readonly List<Border> linhas = new List<Border>();
        int sel;

        public Busca(ShellMac shell, Tema tema)
        {
            this.shell = shell;
            this.tema = tema;
        }

        public void Preparar()
        {
            Janela = JanelaUtil.Nova("MacShell Busca", Brushes.Transparent);
            Janela.Width = LarguraJanela;
            Janela.SizeToContent = SizeToContent.Height;

            var fundo = new Border
            {
                CornerRadius = new CornerRadius(14),
                Background = tema.FundoBusca,
                BorderBrush = tema.Borda,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(20),
                Effect = new DropShadowEffect { BlurRadius = 30, ShadowDepth = 6, Opacity = 0.35, Color = Colors.Black }
            };
            var pilha = new StackPanel();

            var linhaBusca = new DockPanel();
            var lupa = new TextBlock
            {
                Text = "\uE721",
                FontFamily = Estilo.FonteIcones,
                FontSize = 20,
                Foreground = tema.TextoFraco,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 12, 0)
            };
            DockPanel.SetDock(lupa, Dock.Left);
            linhaBusca.Children.Add(lupa);

            var areaTexto = new Grid();
            dica = new TextBlock
            {
                Text = "Buscar apps, fazer contas ou pesquisar na web",
                FontFamily = Estilo.Fonte,
                FontSize = 22,
                Foreground = tema.TextoFraco,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                Margin = new Thickness(3, 0, 0, 0)
            };
            caixa = new TextBox
            {
                FontFamily = Estilo.Fonte,
                FontSize = 22,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = tema.Texto,
                CaretBrush = tema.Texto,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            areaTexto.Children.Add(dica);
            areaTexto.Children.Add(caixa);
            linhaBusca.Children.Add(areaTexto);
            pilha.Children.Add(linhaBusca);

            painel = new StackPanel { Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
            pilha.Children.Add(painel);
            fundo.Child = pilha;
            Janela.Content = fundo;
            conteudoBusca = fundo;

            caixa.TextChanged += (s, e) => Atualizar();
            caixa.PreviewKeyDown += AoTeclar;
            Janela.Deactivated += (s, e) => Esconder();

            hwnd = JanelaUtil.Handle(Janela);
            HwndSource.FromHwnd(hwnd).AddHook(WndProc);
            // Alt+Espaco (como Cmd+Espaco no Mac). Se outro programa ja usa, tenta Ctrl+Alt+Espaco.
            atalhoRegistrado = Native.RegisterHotKey(hwnd, ID_ATALHO, 0x1 | 0x4000, 0x20);
            if (!atalhoRegistrado)
            {
                atalhoRegistrado = Native.RegisterHotKey(hwnd, ID_ATALHO, 0x1 | 0x2 | 0x4000, 0x20);
                Programa.Log("Alt+Espaco ja estava em uso; usando Ctrl+Alt+Espaco");
            }

            // Monta a lista de apps alguns segundos depois de iniciar, sem atrasar a abertura
            var t = new DispatcherTimer(DispatcherPriority.ApplicationIdle);
            t.Interval = TimeSpan.FromSeconds(4);
            t.Tick += (s, e) => { t.Stop(); IndiceApps.Atualizar(); };   // em segundo plano
            t.Start();
        }

        public void Desregistrar()
        {
            if (atalhoRegistrado) Native.UnregisterHotKey(hwnd, ID_ATALHO);
            atalhoRegistrado = false;
        }

        IntPtr WndProc(IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == 0x0312 && wParam.ToInt64() == ID_ATALHO)
            {
                handled = true;
                Alternar();
            }
            return IntPtr.Zero;
        }

        public void Alternar()
        {
            if (Janela.IsVisible) Esconder(); else Mostrar();
        }

        void Mostrar()
        {
            IndiceApps.AtualizarSeVelho(10, () => { if (Janela.IsVisible) Atualizar(); });
            caixa.Text = "";
            Atualizar();
            // No monitor onde esta o mouse, como o menu de apps
            IntPtr monitor = Native.MonitorDoMouse();
            double esc = JanelaUtil.Escala(Janela);
            double fator = Native.FatorDoMonitor(monitor, esc);
            Janela.Width = LarguraJanela * fator;
            conteudoBusca.LayoutTransform = Math.Abs(fator - 1) > 0.01 ? new ScaleTransform(fator, fator) : null;
            var mi = new Native.MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO));
            if (monitor != IntPtr.Zero && Native.GetMonitorInfo(monitor, ref mi))
            {
                var w = mi.rcWork;
                Janela.Left = (w.left + (w.right - w.left - LarguraJanela * fator * esc) / 2) / esc;
                Janela.Top = (w.top + (w.bottom - w.top) * 0.18) / esc;
            }
            else
            {
                Janela.Left = (SystemParameters.PrimaryScreenWidth - Janela.Width) / 2;
                Janela.Top = SystemParameters.PrimaryScreenHeight * 0.18;
            }
            Janela.Show();
            Janela.Activate();
            Native.SetForegroundWindow(hwnd);
            caixa.Focus();
            Keyboard.Focus(caixa);
        }

        void Esconder()
        {
            if (Janela.IsVisible) Janela.Hide();
        }

        static int Pontuar(string nome, string q)
        {
            if (nome.StartsWith(q)) return 0;
            if (nome.Contains(" " + q)) return 1;
            if (nome.Contains(q)) return 2;
            string iniciais = string.Concat(nome.Split(' ').Where(w => w.Length > 0).Select(w => w[0]));
            if (q.Length >= 2 && iniciais.StartsWith(q)) return 3;
            return -1;
        }

        static string Calcular(string q)
        {
            if (!Regex.IsMatch(q, @"^[\d\s\.,\+\-\*/\(\)%]+$")) return null;
            if (!Regex.IsMatch(q, @"\d\s*[\+\-\*/%]\s*[\d\(]")) return null;
            try
            {
                object r = new System.Data.DataTable().Compute(q.Replace(",", "."), "");
                double d = Convert.ToDouble(r, CultureInfo.InvariantCulture);
                if (double.IsNaN(d) || double.IsInfinity(d)) return null;
                return d.ToString("0.##########", Estilo.PtBr);
            }
            catch { return null; }
        }

        void Atualizar()
        {
            string q = caixa.Text.Trim();
            dica.Visibility = caixa.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var res = new List<Resultado>();
            if (q.Length > 0)
            {
                string conta = Calcular(q);
                if (conta != null)
                {
                    res.Add(new Resultado
                    {
                        Titulo = "= " + conta,
                        Sub = "Enter copia o resultado",
                        Glifo = "=",
                        GlifoEhTexto = true,
                        Acao = () => Clipboard.SetText(conta)
                    });
                }
                string qb = IndiceApps.SemAcento(q);
                var achados = IndiceApps.Lista
                    .Select(a => new { A = a, P = Pontuar(a.NomeBusca, qb) })
                    .Where(x => x.P >= 0)
                    .OrderBy(x => x.P).ThenBy(x => x.A.Nome.Length)
                    .Take(7);
                foreach (var x in achados)
                {
                    var app = x.A;
                    res.Add(new Resultado
                    {
                        Titulo = app.Nome,
                        Sub = "Aplicativo",
                        Caminho = app.Caminho,
                        PodeFixar = true,
                        Acao = () => Abrir.Executar(app.Caminho)
                    });
                }
                res.Add(new Resultado
                {
                    Titulo = "Pesquisar \u201C" + q + "\u201D na web",
                    Sub = "Abre no navegador padrão",
                    Glifo = "\uE721",
                    Acao = () => Abrir.Url("https://www.google.com/search?q=" + Uri.EscapeDataString(q))
                });
            }
            resultados = res;
            sel = 0;
            Renderizar();
        }

        void Renderizar()
        {
            painel.Children.Clear();
            linhas.Clear();
            painel.Visibility = resultados.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            for (int i = 0; i < resultados.Count; i++)
            {
                var r = resultados[i];
                int idx = i;
                var linha = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(8, 6, 8, 6),
                    Background = Brushes.Transparent
                };
                var dp = new DockPanel();
                UIElement ic;
                if (r.Caminho != null)
                {
                    var img = Icones.Obter(r.Caminho, 64);
                    if (img != null)
                    {
                        var im = new Image { Source = img, Width = 32, Height = 32 };
                        RenderOptions.SetBitmapScalingMode(im, BitmapScalingMode.HighQuality);
                        ic = im;
                    }
                    else ic = Icones.Letra(r.Titulo, 32);
                }
                else
                {
                    ic = new TextBlock
                    {
                        Text = r.Glifo,
                        FontFamily = r.GlifoEhTexto ? Estilo.Fonte : Estilo.FonteIcones,
                        FontSize = r.GlifoEhTexto ? 24 : 18,
                        Width = 32,
                        TextAlignment = TextAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Foreground = tema.TextoFraco
                    };
                }
                var caixaIcone = new Border { Child = ic, Width = 32, Height = 32, Margin = new Thickness(0, 0, 12, 0) };
                DockPanel.SetDock(caixaIcone, Dock.Left);
                dp.Children.Add(caixaIcone);
                var textos = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                textos.Children.Add(new TextBlock
                {
                    Text = r.Titulo,
                    FontFamily = Estilo.Fonte,
                    FontSize = 15,
                    Foreground = tema.Texto,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                textos.Children.Add(new TextBlock
                {
                    Text = r.Sub,
                    FontFamily = Estilo.Fonte,
                    FontSize = 11,
                    Foreground = tema.TextoFraco
                });
                dp.Children.Add(textos);
                linha.Child = dp;

                linha.MouseEnter += (s, e) => Selecionar(idx);
                linha.MouseLeftButtonUp += (s, e) => { e.Handled = true; Executar(idx); };
                if (r.PodeFixar)
                {
                    linha.MouseRightButtonUp += (s, e) =>
                    {
                        e.Handled = true;
                        var cm = new ContextMenu();
                        cm.Items.Add(ShellMac.Mi("Adicionar ao Dock", () => { DockArquivo.Adicionar(r.Titulo, r.Caminho); shell.RecarregarDock(); }));
                        cm.Items.Add(ShellMac.Mi("Abrir", () => Executar(idx)));
                        cm.PlacementTarget = linha;
                        cm.Placement = PlacementMode.MousePoint;
                        cm.IsOpen = true;
                    };
                }
                linhas.Add(linha);
                painel.Children.Add(linha);
            }
            Selecionar(sel);
        }

        void Selecionar(int i)
        {
            if (linhas.Count == 0) return;
            sel = Math.Max(0, Math.Min(linhas.Count - 1, i));
            for (int k = 0; k < linhas.Count; k++)
            {
                bool s = k == sel;
                linhas[k].Background = s ? tema.Selecao : Brushes.Transparent;
                var dp = (DockPanel)linhas[k].Child;
                var textos = (StackPanel)dp.Children[1];
                ((TextBlock)textos.Children[0]).Foreground = s ? Brushes.White : tema.Texto;
                ((TextBlock)textos.Children[1]).Foreground = s ? Brushes.White : tema.TextoFraco;
            }
        }

        void Executar(int i)
        {
            if (i < 0 || i >= resultados.Count) return;
            var r = resultados[i];
            Esconder();
            try { r.Acao(); } catch (Exception ex) { Programa.Log("Busca: " + ex.Message); }
        }

        void AoTeclar(object s, KeyEventArgs e)
        {
            if (e.Key == Key.Down) { Selecionar(sel + 1); e.Handled = true; }
            else if (e.Key == Key.Up) { Selecionar(sel - 1); e.Handled = true; }
            else if (e.Key == Key.Enter) { Executar(sel); e.Handled = true; }
            else if (e.Key == Key.Escape) { Esconder(); e.Handled = true; }
        }
    }
}
