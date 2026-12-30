using System;
using System.Collections.Generic;
using System.Linq;

namespace PerfilCerto.Core;

/// <summary>Os números da telinha do jogo. LowFps null = ainda há poucos quadros para dizer.</summary>
public sealed record FrameNumbers(double Fps, double FrameMs, double? LowFps, IReadOnlyList<double> RecentMs);

/// <summary>
/// Transforma as horas dos quadros em FPS, 1% mais lentos e gráfico. As contas usam a hora dos próprios
/// quadros, e não a da leitura: o Windows os entrega em blocos de cerca de 1 segundo.
/// </summary>
public sealed class FrameStats
{
    private const double TicksPerMs = TimeSpan.TicksPerMillisecond;
    private static readonly long FpsSpan = TimeSpan.TicksPerSecond;
    /// <summary>O 1% mais lento de um minuto: curto o bastante para acompanhar a cena, longo o bastante para não pular.</summary>
    private static readonly long LowSpan = TimeSpan.TicksPerMinute;
    private static readonly long GraphSpan = 10 * TimeSpan.TicksPerSecond;
    /// <summary>Com menos de 200 quadros, o "1%" seria um ou dois quadros.</summary>
    public const int MinFramesForLow = 200;

    private readonly Queue<(long End, double Ms)> _frames = new();
    private long _last;

    public void Add(IEnumerable<long> times)
    {
        foreach (long t in times)
        {
            if (_last != 0 && t > _last) _frames.Enqueue((t, (t - _last) / TicksPerMs));
            if (t > _last) _last = t;
        }
        while (_frames.Count > 0 && _last - _frames.Peek().End > LowSpan) _frames.Dequeue();
    }

    /// <summary>O jogo parou de desenhar ou mudou: a pausa não pode virar um "quadro" gigante.</summary>
    public void Reset()
    {
        _frames.Clear();
        _last = 0;
    }

    /// <summary>null = ainda não há dois quadros para comparar.</summary>
    public FrameNumbers? Numbers()
    {
        if (_frames.Count == 0) return null;
        double[] lastSecond = Within(FpsSpan);
        if (lastSecond.Length == 0) return null;
        double ms = lastSecond.Average();
        return new FrameNumbers(1000 / ms, ms, Low(), Within(GraphSpan));
    }

    private double[] Within(long span) => _frames.Where(f => _last - f.End < span).Select(f => f.Ms).ToArray();

    /// <summary>A mesma conta da Pontuação: a média dos 1% de quadros mais demorados, em FPS.</summary>
    private double? Low()
    {
        if (_frames.Count < MinFramesForLow) return null;
        return 1000 / _frames.Select(f => f.Ms).OrderDescending().Take(_frames.Count / 100).Average();
    }
}
