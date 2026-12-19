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
        try
        {
            Log.Info($"Baixando a versão {info.Version}");
            string file = "";
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    file = await Updater.DownloadAsync(info, progress);
                    break;
                }
                catch (Exception ex) when (attempt < 3 && Updater.IsNetwork(ex))
                {
                    Log.Info($"Download falhou ({ex.Message}); tentando de novo em 10 s ({attempt} de 3)");
                    progress.Report(0);
                    await Task.Delay(TimeSpan.FromSeconds(10));
                }
            }
            string exe = Updater.Install(file);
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
            Log.Error("Atualização falhou", ex);
            return $"A atualização falhou: {Updater.Explain(ex)}";
        }
        finally
        {
            Updating = false;
        }
    }
}
