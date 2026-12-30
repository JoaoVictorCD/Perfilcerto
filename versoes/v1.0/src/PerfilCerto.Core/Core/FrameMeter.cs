using System;
using PerfilCerto.Hardware;

namespace PerfilCerto.Core;

/// <summary>
/// A medição de quadros do agente: liga no primeiro pedido, troca quando o programa muda e desliga sozinha se
/// ninguém pedir por um tempo (a telinha fechou ou o PerfilCerto caiu).
/// </summary>
public sealed class FrameMeter : IDisposable
{
    public static readonly TimeSpan IdleLimit = TimeSpan.FromSeconds(10);
    /// <summary>Depois de uma falha do Windows, espera antes de tentar de novo: os pedidos chegam a cada segundo.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(30);

    private readonly Func<int, IFrameSource> _open;
    private readonly Func<DateTime> _now;
    private readonly object _gate = new();
    private IFrameSource? _source;
    private DateTime _asked;
    private DateTime _nextTry;
    private string _problem = "";
    private bool _disposed;

    public FrameMeter(Func<int, IFrameSource> open, Func<DateTime>? now = null)
    {
        _open = open;
        _now = now ?? (() => DateTime.UtcNow);
    }

    /// <summary>Os quadros desde o pedido anterior. AgentException = não dá para medir, com o motivo.</summary>
    public long[] Read(int pid)
    {
        lock (_gate)
        {
            _asked = _now();
            if (pid == 0 || _disposed)
            {
                Stop();
                return [];
            }
            if (_source is { } s && (s.Pid != pid || !s.Running))
            {
                if (!s.Running) Wait("O Windows encerrou a leitura de quadros.");
                Stop();
            }
            if (_source is null)
            {
                if (_now() < _nextTry) throw new Agent.AgentException(_problem);
                try { _source = _open(pid); }
                catch (System.ComponentModel.Win32Exception ex)
                {
                    Wait(ex.Message);
                    Log.Error("Quadros do jogo: a leitura não abriu", ex);
                    throw new Agent.AgentException(_problem);
                }
                Log.Info($"Quadros do jogo: medindo o programa {pid}");
            }
            return _source.Drain();
        }
    }

    private void Wait(string problem)
    {
        _problem = problem;
        _nextTry = _now() + RetryAfter;
    }

    public void StopIfIdle()
    {
        lock (_gate)
            if (_source is not null && _now() - _asked > IdleLimit) Stop();
    }

    private void Stop()
    {
        if (_source is null) return;
        _source.Dispose();
        _source = null;
        Log.Info("Quadros do jogo: medição encerrada");
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            Stop();
        }
    }
}
