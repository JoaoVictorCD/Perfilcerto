using System;

namespace PerfilCerto.Hardware;

/// <summary>De onde vêm os quadros de um programa (FrameTrace no agente; simulada nos testes).</summary>
public interface IFrameSource : IDisposable
{
    int Pid { get; }
    bool Running { get; }
    /// <summary>As horas dos quadros desde a última chamada, em unidades de 100 ns.</summary>
    long[] Drain();
}
