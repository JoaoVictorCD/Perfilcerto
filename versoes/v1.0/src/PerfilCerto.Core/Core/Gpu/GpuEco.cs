using System;
using System.Collections.Generic;
using System.Threading;
using PerfilCerto.Hardware;

namespace PerfilCerto.Core;

/// <summary>Postponed = o notebook está para dormir, e a placa ficou como estava.</summary>
public enum EcoResult { Done, Refused, Postponed }

/// <summary>
/// Modo Eco: desliga a placa de vídeo dedicada (o mesmo do G-Helper e do
/// Armoury Crate). Antes, confere o modo Ultimate, XG Mobile, monitor externo e
/// programas usando a placa; o PerfilCerto não fecha programas.
/// </summary>
public static class GpuEco
{
    private static int _working;

    /// <summary>A placa está sendo desligada, religada ou reiniciada agora: não é hora de hibernar.</summary>
    public static bool Working => Volatile.Read(ref _working) > 0;

    private static T Work<T>(Func<T> work)
    {
        Interlocked.Increment(ref _working);
        try { return work(); }
        finally { Interlocked.Decrement(ref _working); }
    }

    public static (bool Ok, string Why) Supported(AsusAcpi? asus)
    {
        if (asus is null) return (false, "Só existe em notebooks ASUS.");
        try
        {
            if (asus.EcoState() < 0) return (false, "A BIOS deste notebook não tem o modo Eco.");
            if (asus.MuxUltimate())
                return (false, "O notebook está no modo Ultimate (só a placa dedicada). Mude para o modo padrão para usar o Eco.");
        }
        catch (Exception ex) { return (false, $"Não foi possível ler o modo Eco ({ex.Message})."); }
        return (true, "Disponível.");
    }

    public static bool IsOn(AsusAcpi? asus)
    {
        if (asus is null) return false;
        try { return asus.EcoState() == 1; }
        catch (Exception) { return false; }
    }

    public static List<string>? AppsUsingGpu(Nvml? nvml)
    {
        if (nvml is null) return null;
        var pids = nvml.RunningPids();
        if (pids is null) return nvml.UtilizationPct() > 10 ? new List<string> { "(placa em uso)" } : new List<string>();
        uint own = (uint)Environment.ProcessId;
        var names = new SortedSet<string>();
        foreach (var pid in pids)
            if (pid != own) names.Add(pid == uint.MaxValue ? "(muitos programas)" : Apps.NameOf(pid));
        return new List<string>(names);
    }

    public static (bool Ok, string Why) CanEnable(AsusAcpi? asus, Nvml? nvml)
    {
        var (ok, why) = Supported(asus);
        if (!ok) return (false, why);
        try
        {
            if (asus!.XgConnected()) return (false, "Há uma XG Mobile conectada.");
            if (asus.ExternalDisplay()) return (false, "Há um monitor externo ligado na placa dedicada.");
        }
        catch (Exception) { }
        var apps = AppsUsingGpu(nvml);
        if (apps is { Count: > 0 })
            return (false, "Programas usando a placa: " + string.Join(", ", apps.GetRange(0, Math.Min(5, apps.Count)))
                           + (apps.Count > 5 ? " e outros" : "") + ". Feche-os e troque de perfil de novo.");
        return (true, "");
    }

    /// <param name="sleepSoon">O notebook está para dormir? Parar os serviços leva segundos: pergunta logo antes de desligar.</param>
    public static (EcoResult Result, string Message) Enable(AsusAcpi asus, GpuHolder holder, Func<bool> sleepSoon) =>
        Work(() => EnableNow(asus, holder, sleepSoon));

    private static (EcoResult Result, string Message) EnableNow(AsusAcpi asus, GpuHolder holder, Func<bool> sleepSoon)
    {
        holder.Release();
        try { NvServices.StopAll(); }
        catch { holder.Parked = false; throw; }        // a placa segue ligada
        if (sleepSoon())
        {
            try { NvServices.RestartAll(); }
            catch (Exception ex) when (ex is Agent.AgentException or System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                Log.Error("Os serviços da NVIDIA não reabriram antes de o notebook dormir", ex);
            }
            finally { holder.Parked = false; }
            return (EcoResult.Postponed, "O notebook está para dormir; a placa continua ligada.");
        }
        try { asus.SetEco(true); }
        catch (Exception ex)
        {
            Disable(asus, holder);
            return (EcoResult.Refused, $"A BIOS recusou o modo Eco ({ex.Message}).");
        }
        Thread.Sleep(500);
        if (!IsOn(asus))
        {
            Disable(asus, holder);
            return (EcoResult.Refused, "A BIOS não confirmou o modo Eco; a placa continua ligada.");
        }
        return (EcoResult.Done, "Placa de vídeo dedicada desligada (modo Eco).");
    }

    private const int LeaveChecks = 20, LeaveStepMs = 500;     // até 10 s

    /// <summary>
    /// A placa saiu do Windows depois de desligada? A BIOS confirma o Eco mesmo quando ela continua presente
    /// (visto em 30/12/2026, com a placa em código 43).
    /// </summary>
    public static bool LeftWindows()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        bool left = Work(() => LeftWindows(() => NvidiaDevice.Find()?.Problem, LeaveChecks, Thread.Sleep));
        Log.Info($"A placa {(left ? "saiu do" : "continua no")} Windows {clock.Elapsed.TotalSeconds:0.0} s depois do modo Eco");
        return left;
    }

    /// <param name="problem">O código de problema da placa no Windows; null = ela não aparece.</param>
    public static bool LeftWindows(Func<int?> problem, int checks, Action<int> wait)
    {
        for (int i = 0; i < checks; i++)
        {
            if (i > 0) wait(LeaveStepMs);
            if (StuckGpu.Left(problem())) return true;
        }
        return false;
    }

    public static bool Disable(AsusAcpi asus, GpuHolder holder) => Work(() => DisableNow(asus, holder));

    private static bool DisableNow(AsusAcpi asus, GpuHolder holder)
    {
        if (holder.Hung) return false;
        try { asus.SetEco(false); }
        catch (Exception ex)
        {
            Log.Error("Não foi possível religar a placa dedicada", ex);
            holder.Parked = IsOn(asus);
            return false;
        }
        bool insist;
        try
        {
            Thread.Sleep(3000);            // a placa precisa reaparecer para o Windows
            insist = CanInsist();
            if (insist) NvServices.RestartAll();
        }
        finally { holder.Parked = false; } // só agora o Monitor pode abrir a NVML; e mesmo se algo falhou, ela não está no Eco
        if (!insist) return AnswersAnyway(holder);
        if (holder.Acquire() is not null) return true;
        Log.Info($"A placa dedicada não respondeu depois de religar ({Nvml.LastOpenError})");
        return RecoverNow(holder);
    }

    /// <summary>Código 43 ou busca presa: a busca é do Windows inteiro, e outro aparelho pode tê-la prendido. Só desiste
    /// da placa se o driver também não responder; sem nova busca e sem reiniciar o dispositivo.</summary>
    private static bool AnswersAnyway(GpuHolder holder)
    {
        if (holder.Acquire() is null)
        {
            holder.GiveUp();
            return false;
        }
        holder.Release();                  // os serviços reiniciam com a conexão fechada
        try { NvServices.RestartAll(); }
        finally { holder.Parked = false; }
        return holder.Acquire() is not null;
    }

    private const int FailedRecheckMs = 2000;

    /// <summary>O Windows marca a placa com o código 43 em duas leituras seguidas? Ligar o Eco assim a deixou quente e
    /// presente no Windows, com a BIOS dizendo que estava desligada (30/12/2026, 15h08).</summary>
    public static bool FailedInWindows() => FailedInWindows(() => NvidiaDevice.Find()?.Problem, Thread.Sleep);

    public static bool FailedInWindows(Func<int?> problem, Action<int> wait)
    {
        if (problem() != StuckGpu.FailedCode) return false;
        wait(FailedRecheckMs);             // uma leitura só pode pegar o driver ainda abrindo
        return problem() == StuckGpu.FailedCode;
    }

    private static bool CanInsist() => CanInsist(() => NvidiaDevice.Find()?.Problem, DeviceRescan.Run, Thread.Sleep);

    /// <summary>
    /// Procura a placa no Windows, se ainda faz sentido. Com o código 43, procurar e reiniciar o dispositivo não a
    /// recuperou nenhuma vez (30/12/2026, 6h29 e 15h03), e uma das tentativas passou do limite de tempo.
    /// </summary>
    /// <returns>false = não procurar mais nem reiniciar o dispositivo.</returns>
    public static bool CanInsist(Func<int?> problem, Func<RescanResult> rescan, Action<int> wait) =>
        !FailedInWindows(problem, wait) && rescan() != RescanResult.Stuck;

    /// <summary>
    /// A placa está ligada, mas o driver não responde: procura o hardware e reinicia o dispositivo dela,
    /// uma vez só. Insistir não ajuda; se falhar, o Monitor pede para reiniciar o Windows.
    /// </summary>
    public static bool Recover(GpuHolder holder) => Work(() => RecoverNow(holder));

    private static bool RecoverNow(GpuHolder holder)
    {
        if (holder.Hung) return false;
        if (!CanInsist()) return AnswersAnyway(holder);
        try
        {
            Thread.Sleep(2000);
            var result = NvidiaDevice.Restart();
            Log.Info($"Placa NVIDIA reiniciada como dispositivo: {result}");
        }
        catch (Exception ex) when (ex is Agent.AgentException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Error("Não foi possível reiniciar a placa NVIDIA", ex);
        }
        finally { NvServices.RestartAll(); }           // o reinício da placa para os serviços
        bool ok = holder.Acquire(new[] { 1, 2, 3, 5 }) is not null;
        holder.RestartFailed = !ok;
        return ok;
    }
}
