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

    public GpuHolder(Func<Nvml?>? opener = null, Nvml? initial = null)
    {
        _opener = opener ?? Nvml.TryOpen;
        _nvml = initial;
    }

    private DateTime? _failingSince;
    private DateTime _lastRescan = DateTime.MinValue;
    private int _rescans;
    private const int MaxRescans = 5;                  // em 21/12/2026 foram 138 seguidas, sem efeito

    /// <summary>Há quanto tempo a placa ligada não responde (null = responde ou está desligada no Eco).</summary>
    public TimeSpan? FailingFor
    {
        get { lock (_gate) return DateTime.UtcNow - _failingSince; }
    }

    /// <summary>A placa já foi reiniciada e continuou sem responder: só resta reiniciar o Windows.</summary>
    public bool RestartFailed { get; set; }

    public Nvml? Get()
    {
        lock (_gate)
        {
            if (_nvml is null && !Parked && DateTime.UtcNow - _lastTry > TimeSpan.FromSeconds(10))
            {
                _lastTry = DateTime.UtcNow;
                _nvml = _opener();
                Track();
            }
            return _nvml;
        }
    }

    /// <summary>Registra no log quando a placa some e quando volta; sem ela por mais de um minuto,
    /// pede ao Windows para procurar o hardware de novo (como o Gerenciador de Dispositivos).</summary>
    private void Track()
    {
        var now = DateTime.UtcNow;
        if (_nvml is not null)
        {
            if (_failingSince is DateTime since)
                Log.Info($"Placa de vídeo NVIDIA respondeu de novo depois de {(now - since).TotalSeconds:0} s");
            _failingSince = null;
            _rescans = 0;
            RestartFailed = false;
            return;
        }
        if (_failingSince is null)
        {
            _failingSince = now;
            Log.Info($"Placa de vídeo NVIDIA não respondeu: {Nvml.LastOpenError}");
        }
        else if (now - _failingSince > TimeSpan.FromMinutes(1) && now - _lastRescan > TimeSpan.FromMinutes(2)
                 && _rescans < MaxRescans)
        {
            _lastRescan = now;
            _rescans++;
            bool ok = DeviceRescan.Run();
            Log.Info($"Placa de vídeo NVIDIA ausente há {(now - _failingSince.Value).TotalMinutes:0} min " +
                     $"({Nvml.LastOpenError}); procurando alterações de hardware: {(ok ? "feito" : "falhou")}");
        }
    }

    public void Release()
    {
        lock (_gate)
        {
            _nvml?.Dispose();
            _nvml = null;
            Parked = true;
            _failingSince = null;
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

/// <summary>
/// Modo Eco: desliga a placa de vídeo dedicada (o mesmo do G-Helper e do
/// Armoury Crate). Antes, confere o modo Ultimate, XG Mobile, monitor externo e
/// programas usando a placa; o PerfilCerto não fecha programas.
/// </summary>
public static class GpuEco
{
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

    public static (bool Ok, string Message) Enable(AsusAcpi asus, GpuHolder holder)
    {
        holder.Release();
        NvServices.StopAll();
        try { asus.SetEco(true); }
        catch (Exception ex)
        {
            Disable(asus, holder);
            return (false, $"A BIOS recusou o modo Eco ({ex.Message}).");
        }
        Thread.Sleep(500);
        if (!IsOn(asus))
        {
            Disable(asus, holder);
            return (false, "A BIOS não confirmou o modo Eco; a placa continua ligada.");
        }
        return (true, "Placa de vídeo dedicada desligada (modo Eco).");
    }

    public static bool Disable(AsusAcpi asus, GpuHolder holder)
    {
        try { asus.SetEco(false); }
        catch (Exception ex)
        {
            Log.Error("Não foi possível religar a placa dedicada", ex);
            return false;
        }
        Thread.Sleep(3000);                // a placa precisa reaparecer para o Windows
        DeviceRescan.Run();
        NvServices.RestartAll();
        if (holder.Acquire() is not null) return true;
        Log.Info($"A placa dedicada não respondeu depois de religar ({Nvml.LastOpenError})");
        return Recover(holder);
    }

    /// <summary>
    /// A placa está ligada, mas o driver não responde: procura o hardware e reinicia o dispositivo dela,
    /// uma vez só. Insistir não ajuda; se falhar, o Monitor pede para reiniciar o Windows.
    /// </summary>
    public static bool Recover(GpuHolder holder)
    {
        try
        {
            DeviceRescan.Run();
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
