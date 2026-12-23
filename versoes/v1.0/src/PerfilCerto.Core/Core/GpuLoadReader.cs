using System;
using System.Diagnostics;

namespace PerfilCerto.Core;

/// <summary>
/// Uso, clock e consumo da NVIDIA. Com a placa parada, o Windows a deixa dormir, e ler qualquer um dos
/// três a acorda (~0,5 s cada; a temperatura e a memória não): com ela dormindo, nem são lidos. O ritmo
/// do PacedRead cobre quando o Windows não sabe dizer se ela dorme, ou ela dorme no meio da leitura.
/// </summary>
public sealed class GpuLoadReader
{
    private readonly PacedRead<int?> _util = new("uso da placa (NVML)");
    private readonly PacedRead<int?> _clock = new("clock da placa (NVML)");
    private readonly PacedRead<double?> _power = new("consumo da placa (NVML)");

    /// <param name="asleep">O Windows pôs a placa para dormir (NvidiaDevice.IsAsleep).</param>
    /// <param name="driverAnswers">A temperatura respondeu. Dormindo e sem resposta é falha do driver: tudo
    /// fica sem leitura, em vez de 0 (que a tela mostra como "parada").</param>
    public (int? Util, int? Clock, double? Power) Read(bool asleep, bool driverAnswers, Func<int?> util,
        Func<int?> clock, Func<double?> power, Action<string, Stopwatch> slow)
    {
        if (!asleep) return (_util.Read(util, slow), _clock.Read(clock, slow), _power.Read(power, slow));
        _util.Forget();                               // ao acordar, nada de repetir o valor de antes
        _clock.Forget();
        _power.Forget();
        return driverAnswers ? (0, 0, null) : (null, null, null);
    }
}
