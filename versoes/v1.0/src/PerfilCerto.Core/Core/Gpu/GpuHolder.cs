using System;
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
