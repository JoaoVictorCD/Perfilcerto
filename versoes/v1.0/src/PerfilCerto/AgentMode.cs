using System;
using System.Diagnostics;
using System.Threading;
using PerfilCerto.Core;
using PerfilCerto.Core.Agent;
using PerfilCerto.Hardware;

namespace PerfilCerto.App;

/// <summary>
/// Os modos sem janela e com administrador: --agente (o servidor) e --instalar-agente (cria a tarefa).
/// Não passam pelo App: sem WPF, nenhuma DLL de fora do .exe e do Windows é carregada com administrador.
/// </summary>
internal static class AgentMode
{
    private const string MutexName = @"Local\PerfilCertoAgente";

    /// <summary>Só o servidor, sem janela nem ícone. Fecha quando a janela pedir.</summary>
    public static int Run()
    {
        Paths.LogName = "agente.log";
        AppDomain.CurrentDomain.UnhandledException += (_, ev) =>      // as threads do servidor não passam pelo catch abaixo
        {
            Log.Error("Agente: erro fatal", ev.ExceptionObject as Exception);
            Log.Flush();
        };
        try
        {
            return Serve();
        }
        catch (Exception ex)            // a borda do processo: sem isto o motivo da queda não ficaria registrado
        {
            Log.Error("Agente: erro fatal", ex);
            return 1;
        }
        finally
        {
            Log.Flush();
        }
    }

    private static int Serve()
    {
        string? exe = Environment.ProcessPath;
        if (!Elevation.IsAdmin || exe is null)
        {
            Log.Info("Agente: aberto sem administrador; encerrando");
            return 1;
        }
        // Depois de uma atualização o agente antigo ainda pode estar saindo: espera a vez.
        using var mutex = new Mutex(false, MutexName);
        bool owned;
        try { owned = mutex.WaitOne(TimeSpan.FromSeconds(20)); }
        catch (AbandonedMutexException) { owned = true; }
        if (!owned)
        {
            Log.Info("Agente: outro agente já está rodando; encerrando");
            return 0;
        }
        Protect(exe);
        Updater.CleanupOld();                       // o .exe antigo da atualização fica numa pasta de administrador
        var server = new AgentServer(App.Version, exe);
        var thread = new Thread(server.Run) { IsBackground = true, Name = "agente" };
        thread.Start();
        thread.Join();
        mutex.ReleaseMutex();
        if (server.RestartWith is string next)
        {
            Log.Info($"Agente: abrindo a versão nova ({next})");
            using var started = Process.Start(new ProcessStartInfo(next, "--agente") { UseShellExecute = false });
        }
        return 0;
    }

    /// <summary>--instalar-agente (aberto com a confirmação de administrador pela janela).</summary>
    public static int Install()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            string? error = !Elevation.IsAdmin ? "sem administrador" : exe is null ? "caminho do programa desconhecido" : Startup.InstallAgent(exe);
            if (error is null) Protect(exe!);
            Log.Info(error is null ? $"Agente instalado ({exe})" : $"Instalar o agente falhou: {error}");
            return error is null ? 0 : 1;
        }
        catch (Exception ex)
        {
            Log.Error("Instalar o agente falhou", ex);
            return 1;
        }
        finally
        {
            Log.Flush();
        }
    }

    /// <summary>Conserta a permissão que a atualização até a alpha.74 deixava no .exe. Se falhar, o agente segue como antes.</summary>
    private static void Protect(string exe)
    {
        try
        {
            if (ProtectedFile.InheritFromFolder(exe))
                Log.Info("Agente: a permissão do programa foi consertada; só administradores podem trocá-lo");
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Error("Agente: não deu para consertar a permissão do programa; outro programa ainda poderia trocá-lo", ex);
        }
    }
}
