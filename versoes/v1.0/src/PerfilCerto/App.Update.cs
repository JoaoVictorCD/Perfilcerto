using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using PerfilCerto.App.Tray;
using PerfilCerto.App.UI;
using PerfilCerto.Core;
using PerfilCerto.Core.Agent;
using PerfilCerto.Hardware;

namespace PerfilCerto.App;

/// <summary>Atualização automática: procurar (sozinho) e instalar (só com o clique do usuário).</summary>
public partial class App
{
    /// <summary>Consulta as Releases. Não baixa nada.</summary>
    public async Task CheckForUpdates()
    {
        try
        {
            AvailableUpdate = await Updater.CheckAsync(Version);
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
        if (Updating) return null;
        Updating = true;
        // A barra do Mac roda deste mesmo .exe: fecha antes da troca (depois dela, faltariam arquivos para a
        // barra fechar direito, e o .exe antigo ficaria preso). Se a atualização falhar, abre de novo.
        bool barWasOpen = Config.Load().MacShell && MacShellHost.IsRunning;
        if (barWasOpen && !await Task.Run(() => MacShellHost.Stop(TimeSpan.FromSeconds(8))))
            Log.Info("Aparência: o MacShell não fechou a tempo para a atualização");
        try
        {
            Log.Info($"Baixando a versão {info.Version}");
            string exe;
            if (_agent is not null)
            {
                // Sem administrador a janela não troca o .exe (pasta de programas): o agente baixa, confere,
                // troca e reabre a si mesmo na versão nova.
                exe = await Task.Run(() => AgentClient.Update(progress.Report));
                _agent.Dispose();
            }
            else
            {
                string file = await Updater.DownloadWithRetryAsync(info, progress);
                exe = Updater.Install(file);
            }
            Log.Info($"Instalada a versão {info.Version}; reabrindo");
            Window?.CloseForReal();
            Tray.Dispose();
            _mutex?.ReleaseMutex();           // a versão nova precisa da trava de instância única
            _mutex?.Dispose();
            _mutex = null;
            Updater.StartNew(exe);
            Sensors.Dispose();
            _gpu?.Dispose();
            _asus?.Dispose();
            Shutdown();
            return null;
        }
        catch (Exception ex)
        {
            if (barWasOpen) MacShellHost.StartIfEnabled(Environment.ProcessPath, true);
            Log.Error("Atualização falhou", ex);
            return $"A atualização falhou: {Updater.Explain(ex)}";
        }
        finally
        {
            Updating = false;
        }
    }
}
