using System;
using PerfilCerto.Hardware;

namespace PerfilCerto.Core;

/// <summary>
/// Vigia se a temperatura da placa continua sendo lida durante um teste de carga. A leitura que falta chega
/// como zero (GpuReading), e zero nunca alcança o limite: sem esta conferência, o teste seguiria às cegas.
/// </summary>
public sealed class HeatGuard
{
    public const string NoHeatText = "O PerfilCerto não conseguiu ler a temperatura da placa de vídeo (hoje ele só lê a de placas NVIDIA). " +
                                     "Sem ela, a pontuação e o teste de estresse não rodam.";

    public const string LostText = "a temperatura da placa de vídeo deixou de ser lida, e o teste parou por segurança";

    /// <summary>Leituras seguidas sem temperatura até parar (uma por segundo): uma falha isolada do driver não conta.</summary>
    public const int MaxMisses = 3;

    private readonly Func<GpuReading> _read;
    private readonly bool _required;
    private int _misses;

    /// <param name="required">false = o teste pode seguir sem a temperatura da placa (TestedModel.HeatRequired).</param>
    public HeatGuard(Func<GpuReading> read, bool required)
    {
        _read = read;
        _required = required;
    }

    public bool Lost => _required && _misses >= MaxMisses;

    /// <summary>Antes de começar a carga: há temperatura, ou este computador não a exige?</summary>
    public bool CanStart() => !_required || _read().Temp > 0;

    public GpuReading Read()
    {
        var reading = _read();
        _misses = reading.Temp > 0 ? 0 : _misses + 1;
        return reading;
    }
}
