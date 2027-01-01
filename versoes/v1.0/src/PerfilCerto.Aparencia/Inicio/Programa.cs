// MacShell - dock, barra superior e busca no estilo macOS para Windows 11.
// Agora faz parte do PerfilCerto (aba Personalização, Aparência do Mac): roda num processo separado, o mesmo
// .exe aberto com "--aparencia". Os arquivos do usuario (config.txt, dock.txt, logo, papel de
// parede) continuam em %LOCALAPPDATA%\MacShell.
//
// Desempenho: roda com prioridade "abaixo do normal", nao faz nada pesado em segundo plano
// e se esconde sozinho quando um jogo ou video fica em tela cheia.

using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;

namespace MacShell
{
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

            // "--aparencia --papel" e o processo do papel de parede animado, aberto pela barra. Uma barra de antes da
            // alpha.105, ainda aberta durante a atualização, não manda o lugar na tela: vale a tela inteira
            if (args.Length >= 3 && args[0] == ProcessoDoPapel.Modo)
                return ProcessoDoPapel.Rodar(args[1], args[2], args.Length >= 4 ? args[3] : "");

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
                Acrescentar(arq, DateTime.Now.ToString("s") + " " + msg + Environment.NewLine);
            }
            catch { }
        }

        // A barra, o vigia e o papel animado escrevem no mesmo arquivo: espera a vez em vez de perder a linha
        static void Acrescentar(string arq, string linha)
        {
            for (int tentativa = 1; ; tentativa++)
            {
                try { File.AppendAllText(arq, linha); return; }
                catch (IOException) when (tentativa < 4) { Thread.Sleep(5 * tentativa); }
            }
        }
    }
}
