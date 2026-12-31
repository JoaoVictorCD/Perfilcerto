using System;
using System.Threading.Tasks;
using PerfilCerto.Core;
using PerfilCerto.Core.Agent;

namespace PerfilCerto.App;

/// <summary>Atualização automática: procurar (sozinho) e instalar (só com o clique do usuário).</summary>
public partial class App
{
    /// <summary>Consulta as Releases. Não baixa nada. false = não deu para consultar.</summary>
    public async Task<bool> CheckForUpdates()
    {
        bool checkedNow = false;
        try
        {
            AvailableUpdate = await Updater.CheckAsync(Version);
            checkedNow = true;
            UpdateStatus = AvailableUpdate is null
                ? $"Você está na versão mais nova ({Version}). Verificado às {DateTime.Now:HH:mm}."
                : $"Versão {AvailableUpdate.Version} disponível.";
            if (AvailableUpdate is not null && AvailableUpdate.Version != _notifiedVersion)
            {
                _notifiedVersion = AvailableUpdate.Version;
                Log.Info($"Atualização disponível: {AvailableUpdate.Version}");
                Tray.Notify($"Versão {AvailableUpdate.Version} disponível",
                            "Abra o PerfilCerto, aba Sobre, e clique em Atualizar.");
            }
        }
        catch (Exception ex)
        {
            UpdateStatus = ex is System.Net.Http.HttpRequestException { StatusCode: null, InnerException: not null } || ex is TaskCanceledException
                ? Updater.Explain(ex)
                : ex is System.Net.Http.HttpRequestException ? ex.Message : $"Não foi possível verificar ({ex.Message}).";
        }
        string summary = AvailableUpdate is not null ? "" : UpdateStatus.StartsWith("Você está") ? "Verificação de atualização: nenhuma versão mais nova" : $"Verificação de atualização falhou: {UpdateStatus}";
        if (summary != "" && summary != _lastCheckLog) { _lastCheckLog = summary; Log.Info(summary); }
        Window?.RefreshUpdate();
        return checkedNow;
    }

    /// <summary>
    /// Baixando ou instalando uma atualização: nenhum teste começa enquanto isso (em 18/12 um
    /// diagnóstico começou durante o download e foi cortado no meio quando o programa reabriu).
    /// </summary>
    public bool Updating { get; private set; }

    /// <summary>Baixa, confere o SHA-256, troca o .exe e reabre na versão nova.</summary>
    public async Task<string?> InstallUpdate(IProgress<double> progress)
    {
        var info = AvailableUpdate;
        if (info is null) return "Nenhuma atualização disponível.";
        if (Updater.CurrentExe() is null) return "Só dá para atualizar o PerfilCerto-v1.exe publicado.";
        if (Profiles.Switching) return "Espere a troca de perfil terminar.";
        if (Optimizing || Diagnosing || Benchmarking) return "Espere a otimização, o diagnóstico ou a pontuação terminar.";
        if (Updating) return "A atualização já está em andamento. O programa reabre sozinho quando ela terminar.";
        Updating = true;
        bool barWasOpen = false;
        try                                   // tudo aqui dentro: um erro fora dele deixaria Updating ligado até reabrir
        {
            // A barra do Mac roda deste mesmo .exe: fecha antes da troca (depois dela, faltariam arquivos para a
            // barra fechar direito, e o .exe antigo ficaria preso). Se a atualização falhar, abre de novo.
            barWasOpen = Config.Load().MacShell && MacShellHost.IsRunning;
            bool barClosed = barWasOpen && await Task.Run(() => MacShellHost.Stop(TimeSpan.FromSeconds(8)));
            if (barWasOpen && !barClosed)
                Log.Info("Aparência: o MacShell não fechou a tempo para a atualização");
            Log.Info($"Baixando a atualização (anunciada: {info.Version})");
            string exe, version = info.Version;
            if (_agent is not null)
            {
                // Sem administrador a janela não troca o .exe (pasta de programas): o agente baixa, confere,
                // troca e reabre a si mesmo na versão nova.
                (exe, string? installed) = await Task.Run(() => AgentClient.Update(progress.Report));
                version = installed ?? version;
                _agent.Dispose();
            }
            else
            {
                string file = await Updater.DownloadWithRetryAsync(info, progress);
                exe = Updater.Install(file);
            }
            Log.Info($"Instalada a versão {version}; reabrindo");
            await Reopen(exe, version, barClosed);
            return null;
        }
        catch (Exception ex)
        {
            Log.Error("Atualização falhou", ex);
            if (barWasOpen) MacShellHost.StartIfEnabled(Environment.ProcessPath, true);
            return $"A atualização falhou: {Updater.Explain(ex)}";
        }
        finally
        {
            Updating = false;
        }
    }

    /// <summary>O que dizer depois que este processo soltar tudo (Program mostra), ou null.</summary>
    public string? ExitMessage { get; private set; }

    /// <summary>Passa a vez para a versão nova. Daqui não há volta (o .exe já foi trocado): este processo sempre
    /// fecha, mesmo com erro. Antes, um erro aqui o deixava aberto sem janela, sem ícone e sem aviso.</summary>
    private Task Reopen(string exe, string version, bool barClosed) => Updater.HandOverAsync(
        release: ReleaseSteps(),
        open: () => Updater.StartNewAsync(exe),
        notOpened: ex => ExitMessage = Updater.NotOpenedText(version, exe, ex, barClosed),
        cleanup: CleanupSteps(),
        exit: Shutdown);

    /// <summary>O que soltar para a próxima cópia poder assumir.</summary>
    private Action[] ReleaseSteps() =>
    [
        DropNext,                         // numa atualização, a cópia só com o ícone à espera é da versão antiga
        StopShowing,
        StopGpuWatch,
        CloseGameScreen,                  // solta o atalho do teclado, que a próxima registra
        () => Window?.CloseForReal(),
        () => Tray.Dispose(),
        StopStatusFeed,                   // com dois canais ao mesmo tempo, a barra não reconhece o da próxima
        () => _mutex?.ReleaseMutex(),     // a próxima precisa da trava de instância única
        () => _mutex?.Dispose(),
        () => _mutex = null,
    ];

    /// <summary>Abrir pelo atalho passa a chamar a próxima cópia; um clique que esta não chegou a atender vai junto.</summary>
    private void StopShowing()
    {
        _stopShowing.Set();
        _showThread?.Join(TimeSpan.FromSeconds(1));
        if (_showPending) _showEvent?.Set();
    }

    private Action[] CleanupSteps() => [() => Sensors.Dispose(), () => _gpu?.Dispose(), () => _asus?.Dispose()];
}
