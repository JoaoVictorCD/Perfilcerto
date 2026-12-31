using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using PerfilCerto.Core;
using PerfilCerto.Core.Agent;
using PerfilCerto.Hardware;

namespace PerfilCerto.App;

/// <summary>Devolver a memória da janela fechada: uma cópia só com o ícone assume, e esta sai (ver TrayReturn).</summary>
public partial class App
{
    private const string ReadyEventName = @"Local\PerfilCertoPronta";

    private bool _returnFailed;          // não deu certo uma vez: não insiste a cada minuto
    private Process? _next;              // a cópia que está abrindo; só existe durante a passagem

    private bool CanReturn()
    {
        // Sem o agente (aberto como administrador), a cópia pediria a confirmação do Windows de novo
        if (_agent is null || Window is null) return false;
        bool busy = TestRunning || SwitchingNow || Profiles.Pending is not null || Window.Working || Tray.MenuOpen
                    || _gameScreen is { InUse: true };      // no meio do jogo a tela piscaria, ou voltaria depois de escondida
        bool problem = Battery.LimitProblem is not null || _gpu is { FailingFor: not null } or { RestartFailed: true }
                       || _stuckGpu.Suspected;
        return TrayReturn.ShouldReturn(DateTime.UtcNow - Window.HiddenAt, DateTime.UtcNow - Tray.NotifiedAt,
                                       TimeSpan.FromMilliseconds(Environment.TickCount64 - Interlocked.Read(ref _powerChangedAt)), busy, problem);
    }

    /// <summary>Chamado a cada minuto na thread da janela.</summary>
    private async Task ReturnToTray()
    {
        if (_returnFailed || _next is not null || !CanReturn() || Environment.ProcessPath is not string exe) return;
        Process? next = null;
        try
        {
            using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, ReadyEventName);
            ready.Reset();                                  // uma tentativa anterior pode ter deixado o sinal
            var args = TrayReturn.Arguments(new TrayReturn.Handover(Battery.OnAc(), _notifiedVersion));
            next = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false })
                       ?? throw new InvalidOperationException("O Windows não abriu a cópia.");
            _next = next;
            var outcome = await TrayReturn.PassAsync(() => ready.WaitOne(0), () => next.HasExited, CanReturn, DropNext, Leave);
            if (outcome == TrayReturn.Outcome.NextFailed)
            {
                _returnFailed = true;
                Log.Info("A cópia só com o ícone não ficou pronta; esta continua aberta, com a memória da janela em uso");
            }
        }
        catch (Exception ex) when (ex is Win32Exception or System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (next is not null && _next != next) return;      // "Sair" durante a espera: já foi encerrada
            DropNext();
            _returnFailed = true;
            Log.Error("A cópia só com o ícone não abriu; esta continua aberta, com a memória da janela em uso", ex);
        }
    }

    private void Leave()
    {
        _next?.Dispose();
        _next = null;                       // daqui em diante ela é o PerfilCerto: nada mais a encerra
        Log.Info("Janela fechada há mais de 2 minutos: a cópia só com o ícone assume, para devolver a memória");
        _ = Updater.HandOverAsync(ReleaseSteps(), () => Task.CompletedTask, _ => { },
                                  [.. CleanupSteps(), () => _agent?.Dispose()], Shutdown);      // o agente continua aberto
    }

    /// <summary>Encerra a cópia que esta abriu e que ainda espera a vez: ela não tocou em nada.</summary>
    private void DropNext()
    {
        if (_next is not { } next) return;
        _next = null;
        try { next.Kill(); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Log.Info($"A cópia só com o ícone não foi encerrada ({ex.Message}); ela sai sozinha se não receber a vez");
        }
        next.Dispose();
    }

    /// <summary>
    /// A cópia só com o ícone: prepara o que pode falhar, avisa que está pronta e só então espera a vez. Sem perguntas
    /// na tela: se algo falta, fecha, e a anterior continua. false = não assumiu.
    /// </summary>
    private bool TakeOver()
    {
        if (Elevation.IsAdmin) return false;
        var client = AgentClient.TryConnect(5000);
        if (client is null || client.Version != Version)
        {
            Log.Info("A cópia só com o ícone fechou: o agente não respondeu ou é de outra versão");
            client?.Dispose();
            return false;
        }
        Elevation.UseAgent(client);
        _agent = client;
        _showEvent = CreateShowEvent();       // já aqui: um clique no atalho durante a passagem fica guardado
        if (EventWaitHandle.TryOpenExisting(ReadyEventName, out var ready))
            using (ready) ready.Set();
        if (WaitForPrevious()) return true;
        client.Dispose();
        return false;
    }

    private bool WaitForPrevious()
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TrayReturn.WaitPrevious)
        {
            try
            {
                _mutex = new Mutex(true, MutexName, out bool created);
                if (created) return true;
                _mutex.Dispose();
                _mutex = null;
            }
            catch (UnauthorizedAccessException) { break; }      // uma cópia como administrador ocupou o lugar
            Thread.Sleep(50);
        }
        Log.Info("A cópia só com o ícone não recebeu a vez e fechou; outra já está aberta");
        return false;
    }
}
