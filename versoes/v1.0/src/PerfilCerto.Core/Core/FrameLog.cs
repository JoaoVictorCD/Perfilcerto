using System.Collections.Generic;
using System.Linq;

namespace PerfilCerto.Core;

/// <summary>
/// Os quadros que o Windows avisou desde a última leitura, em unidades de 100 ns. Um jogo pode ter mais de
/// uma superfície de imagem (um menu ou vídeo à parte): vale a que entregou mais quadros, para não somar as duas.
/// </summary>
public sealed class FrameLog
{
    /// <summary>Quem lê pede a cada segundo; se parar de pedir, a lista não cresce sem fim.</summary>
    public const int MaxFrames = 4000;

    private readonly object _gate = new();
    private readonly Dictionary<ulong, List<long>> _bySurface = new();
    private int _count;

    public void Add(ulong surface, long time)
    {
        lock (_gate)
        {
            if (_count >= MaxFrames) Clear();
            if (!_bySurface.TryGetValue(surface, out var frames)) _bySurface[surface] = frames = new List<long>();
            frames.Add(time);
            _count++;
        }
    }

    /// <summary>Entrega e esquece. Em ordem: o Windows junta os eventos de vários núcleos.</summary>
    public long[] Drain()
    {
        lock (_gate)
        {
            long[] busiest = _bySurface.Count == 0 ? [] : [.. _bySurface.Values.MaxBy(f => f.Count)!.Order()];
            Clear();
            return busiest;
        }
    }

    private void Clear()
    {
        _bySurface.Clear();
        _count = 0;
    }
}
