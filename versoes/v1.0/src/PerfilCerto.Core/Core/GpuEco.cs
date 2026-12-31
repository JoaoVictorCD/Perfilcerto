using System;
using System.Collections.Generic;
using System.Threading;
using PerfilCerto.Hardware;

namespace PerfilCerto.Core;

/// <summary>
/// Guarda a conexão com a NVML que o programa inteiro usa. Quando a placa é
/// desligada (modo Eco), a conexão é fechada e ninguém tenta reabrir até ela
/// ser religada; fora isso, Get() reabre sozinho, no máximo a cada 10 s.
/// </summary>
public sealed class GpuHolder : IDisposable
{
    private readonly object _gate = new();
    private readonly Func<Nvml?> _opener;
    private Nvml? _nvml;
    private DateTime _lastTry = DateTime.MinValue;
    public bool Parked { get; set; }

    /// <param name="hung">O programa já tinha desistido da placa desde que o Windows ligou.</param>
    public GpuHolder(Func<Nvml?>? opener = null, Nvml? initial = null, bool hung = false)
    {
        _opener = opener ?? Nvml.TryOpen;
        _nvml = initial;
        _hung = hung;
    }

    private long _failingSince;                        // DateTime.Ticks em UTC; 0 = não está falhando
    private volatile bool _hung;
    private DateTime _lastRescan = DateTime.MinValue;
    private int _rescans;
    private const int MaxRescans = 5;                  // em 21/12/2026 foram 138 seguidas, sem efeito

    /// <summary>Há quanto tempo a placa ligada não responde (null = responde ou está desligada no Eco).</summary>
    public TimeSpan? FailingFor
    {
        get                                            // sem trava: a janela lê isto, e abrir a NVML pode levar 10 s
        {
            long since = Interlocked.Read(ref _failingSince);
            return since == 0 ? null : DateTime.UtcNow - new DateTime(since, DateTimeKind.Utc);
        }
    }

    /// <summary>A placa já foi reiniciada e continuou sem responder: só resta reiniciar o Windows.</summary>
    public bool RestartFailed { get; set; }

    /// <summary>
    /// A placa não responde e insistir não adianta: ninguém mais tenta abrir, procurar nem desligar ela até o Windows
    /// ser reiniciado. Insistir prendeu uma busca do Windows em 30/12/2026.
    /// </summary>
    public bool Hung => _hung;

    /// <summary>Chamado ao desistir, para lembrar disso se o programa for reaberto antes de o Windows reiniciar.</summary>
    public Action? GaveUp { get; set; }

    public void GiveUp()
    {
        lock (_gate)
        {
            if (_hung) return;
            _hung = true;
            Parked = false;
            _nvml?.Dispose();
            _nvml = null;
        }
        Log.Info("A placa NVIDIA não responde: o PerfilCerto não mexe mais nela até o Windows ser reiniciado");
        GaveUp?.Invoke();
    }

    public Nvml? Get()
    {
        bool search = false;
        Nvml? nvml;
        lock (_gate)
        {
            if (_nvml is null && !Parked && !_hung && DateTime.UtcNow - _lastTry > TimeSpan.FromSeconds(10))
            {
                _lastTry = DateTime.UtcNow;
                _nvml = _opener();
                search = Track();
            }
            nvml = _nvml;
        }
        if (search) Search(() => NvidiaDevice.Find()?.Problem, DeviceRescan.Run);      // fora da trava: pode levar 30 s
        return nvml;
    }

    /// <summary>Registra no log quando a placa some e quando volta.</summary>
    /// <returns>true = sem ela há mais de um minuto: é hora de o Windows procurar o hardware de novo.</returns>
    private bool Track()
    {
        var now = DateTime.UtcNow;
        if (_nvml is not null)
        {
            if (FailingFor is TimeSpan failed)
                Log.Info($"Placa de vídeo NVIDIA respondeu de novo depois de {failed.TotalSeconds:0} s");
            Interlocked.Exchange(ref _failingSince, 0);
            _rescans = 0;
            RestartFailed = false;
            return false;
        }
        if (FailingFor is not TimeSpan failing)
        {
            Interlocked.Exchange(ref _failingSince, now.Ticks);
            Log.Info($"Placa de vídeo NVIDIA não respondeu: {Nvml.LastOpenError}");
            return false;
        }
        if (failing <= TimeSpan.FromMinutes(1) || now - _lastRescan <= TimeSpan.FromMinutes(2) || _rescans >= MaxRescans) return false;
        _lastRescan = now;
        _rescans++;
        return true;
    }

    /// <summary>Como o "Procurar alterações de hardware" do Gerenciador de Dispositivos. Presa, só não procura mais: a
    /// placa pode estar boa, com o driver sendo atualizado ou outro aparelho segurando a busca.</summary>
    public void Search(Func<int?> problem, Func<RescanResult> rescan)
    {
        if (problem() == StuckGpu.FailedCode) return;      // procurar não a recupera (ver GpuEco.CanInsist)
        var result = rescan();
        Log.Info($"Placa de vídeo NVIDIA ausente há {FailingFor?.TotalMinutes:0} min ({Nvml.LastOpenError}); " +
                 $"procurando alterações de hardware: {(result == RescanResult.Done ? "feito" : result == RescanResult.Stuck ? "não terminou" : "falhou")}");
        if (result != RescanResult.Stuck) return;
        lock (_gate) _rescans = MaxRescans;
    }

    public void Release()
    {
        lock (_gate)
        {
            _nvml?.Dispose();
            _nvml = null;
            Parked = true;
            Interlocked.Exchange(ref _failingSince, 0);
            _rescans = 0;
            RestartFailed = false;
        }
    }

    public Nvml? Acquire(int[]? waitsSeconds = null)
    {
        lock (_gate) Parked = false;
        foreach (int wait in waitsSeconds ?? new[] { 1, 1, 2, 2, 3, 5 })
        {
            lock (_gate)
            {
                if (_hung) return null;
                _nvml ??= _opener();
                Track();
                if (_nvml is not null) return _nvml;
            }
            Thread.Sleep(wait * 1000);
        }
        return null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _nvml?.Dispose();
            _nvml = null;
        }
    }
}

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
