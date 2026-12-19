using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using PerfilCerto.Core;
using PerfilCerto.Core.Agent;
using PerfilCerto.Hardware;
// Dentro de App, "Startup" seria o evento do Application.
using StartupTasks = PerfilCerto.Hardware.Startup;

namespace PerfilCerto.App;

/// <summary>
/// A janela roda sem administrador (assim o Claude consegue clicar nela pelo Windows) e o que
/// exige administrador vai para o agente: este mesmo .exe aberto com --agente pela tarefa
/// agendada "PerfilCerto agente". Sem o agente, o programa volta a abrir como administrador,
/// como até a 1.0.0-alpha.30.
/// </summary>
public partial class App
{
    private const string AgentMutexName = @"Local\PerfilCertoAgente";
    private static readonly TimeSpan AgentStartWait = TimeSpan.FromSeconds(15);

    private AgentClient? _agent;
    private Mutex? _agentMutex;

    /// <summary>--agente: só o servidor, sem janela nem ícone. Fecha quando a janela pedir.</summary>
    private void RunAgentMode()
    {
        Paths.LogName = "agente.log";
        string? exe = Environment.ProcessPath;
        if (!Elevation.IsAdmin || exe is null)
        {
            Log.Info("Agente: aberto sem administrador; encerrando");
            Shutdown(1);
            return;
        }
        // Depois de uma atualização o agente antigo ainda pode estar saindo: espera a vez.
        _agentMutex = new Mutex(false, AgentMutexName);
        bool owned;
        try { owned = _agentMutex.WaitOne(TimeSpan.FromSeconds(20)); }
        catch (AbandonedMutexException) { owned = true; }
        if (!owned)
        {
            Log.Info("Agente: outro agente já está rodando; encerrando");
            Shutdown(0);
            return;
        }
        Updater.CleanupOld();                       // o .exe antigo da atualização fica numa pasta de administrador
        var server = new AgentServer(Version, exe);
        new Thread(() =>
        {
            server.Run();
            Dispatcher.Invoke(() =>
            {
                _agentMutex?.ReleaseMutex();
                if (server.RestartWith is string next)
                {
                    Log.Info($"Agente: abrindo a versão nova ({next})");
                    Process.Start(new ProcessStartInfo(next, "--agente") { UseShellExecute = false });
                }
                Shutdown(0);
            });
        }) { IsBackground = true, Name = "agente" }.Start();
    }

    /// <summary>--instalar-agente (aberto com a confirmação de administrador pela janela).</summary>
    private void RunInstallMode()
    {
        string? exe = Environment.ProcessPath;
        string? error = !Elevation.IsAdmin ? "sem administrador" : exe is null ? "caminho do programa desconhecido" : StartupTasks.InstallAgent(exe);
        Log.Info(error is null ? $"Agente instalado ({exe})" : $"Instalar o agente falhou: {error}");
        Shutdown(error is null ? 0 : 1);
    }

    /// <summary>
    /// Janela sem administrador: conecta ao agente, abrindo-o pela tarefa se preciso (e trocando um
    /// agente de outra versão). Sem a tarefa, pergunta se instala (uma confirmação do Windows).
    /// false = sem agente.
    /// </summary>
    private bool ConnectAgent()
    {
        var client = AgentClient.TryConnect(500);
        if (client is not null && client.Version != Version)
        {
            Log.Info($"Agente na versão {client.Version}; trocando pelo da {Version}");
            client.Quit();
            client.Dispose();
            client = null;
            Thread.Sleep(500);
        }
        if (client is null && StartupTasks.RunAgent())
            client = AgentClient.WaitFor(AgentStartWait);
        if (client is null && AskInstallAgent())
            client = StartupTasks.RunAgent() ? AgentClient.WaitFor(AgentStartWait) : null;
        if (client is null) return false;
        Elevation.UseAgent(client);
        _agent = client;
        Log.Info($"Janela sem administrador; agente {client.Version} conectado");
        return true;
    }

    private bool AskInstallAgent()
    {
        var answer = MessageBox.Show(
            "O PerfilCerto agora abre a janela sem administrador e deixa os ajustes de hardware (BIOS da ASUS, " +
            "placa de vídeo e planos de energia) com um agente em segundo plano.\n\n" +
            "O agente é instalado uma vez como tarefa agendada, e o Windows vai pedir a confirmação de administrador.\n\n" +
            "Instalar agora? (Não: o PerfilCerto abre como administrador, como antes.)",
            "PerfilCerto", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes || Environment.ProcessPath is not string exe) return false;
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, "--instalar-agente") { UseShellExecute = true, Verb = "runas" });
            if (p is null) return false;
            p.WaitForExit();
            return p.ExitCode == 0;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)    // cancelou a confirmação
        {
            return false;
        }
    }

    /// <summary>Sem agente: reabre como administrador (o jeito de antes). false = o usuário cancelou.</summary>
    private bool RelaunchAsAdmin()
    {
        if (Environment.ProcessPath is not string exe) return false;
        _mutex?.ReleaseMutex();                 // a cópia com administrador precisa da trava de instância única
        _mutex?.Dispose();
        _mutex = null;
        try
        {
            Process.Start(new ProcessStartInfo(exe, "--admin") { UseShellExecute = true, Verb = "runas" });
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            _mutex = new Mutex(true, MutexName, out _);
            return false;
        }
    }

    /// <summary>
    /// Instância única. Uma cópia aberta como administrador cria a trava sem dar acesso a esta:
    /// aí o Windows recusa, e a espera cobre a cópia que está passando a vez (HandOffToNormalWindow).
    /// </summary>
    private bool AcquireSingleInstance()
    {
        var until = DateTime.UtcNow.AddSeconds(6);
        while (true)
        {
            try
            {
                _mutex = new Mutex(true, MutexName, out bool created);
                if (created) return true;
                _mutex.Dispose();
                _mutex = null;
                if (EventWaitHandle.TryOpenExisting(ShowEventName, out var other))
                    other.Set();                   // a v1.0 já aberta mostra a janela dela
                else
                    MessageBox.Show("A versão em Python do PerfilCerto está aberta (ícone perto do relógio).\n\n" +
                                    "Feche-a pelo menu do ícone (Sair) e abra esta de novo.",
                                    "PerfilCerto", MessageBoxButton.OK, MessageBoxImage.Information);
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                if (DateTime.UtcNow > until)
                {
                    MessageBox.Show("O PerfilCerto já está aberto como administrador (ícone perto do relógio).\n\n" +
                                    "Feche-o pelo menu do ícone (Sair) e abra de novo: a janela passa a abrir sem administrador.",
                                    "PerfilCerto", MessageBoxButton.OK, MessageBoxImage.Information);
                    return false;
                }
                Thread.Sleep(300);
            }
        }
    }

    /// <summary>
    /// Aberto como administrador (tarefa antiga, atualização vinda da alpha.30 ou "executar como
    /// administrador"): instala o agente sem perguntar, confere que ele responde e reabre a janela
    /// sem administrador pelo Explorer. true = passou a vez; esta cópia deve fechar.
    /// </summary>
    private bool HandOffToNormalWindow()
    {
        if (Updater.CurrentExe() is not string exe) return false;
        string? error = StartupTasks.InstallAgent(exe);
        if (error is not null)
        {
            Log.Info($"Agente: instalação falhou ({error}); seguindo como administrador");
            return false;
        }
        if (!StartupTasks.RunAgent() || AgentClient.WaitFor(AgentStartWait) is not { } probe)
        {
            Log.Info("Agente: não respondeu; seguindo como administrador");
            return false;
        }
        probe.Dispose();
        Log.Info("Reabrindo a janela sem administrador");
        _mutex?.ReleaseMutex();
        _mutex?.Dispose();
        _mutex = null;
        // O Explorer abre programas sem administrador; ele não repassa argumentos, então a bandeja
        // fica para a próxima entrada no Windows.
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{exe}\"") { UseShellExecute = false });
        return true;
    }
}
