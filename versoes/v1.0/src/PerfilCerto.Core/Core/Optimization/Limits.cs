using System;

namespace PerfilCerto.Core;

/// <summary>
/// Limites de segurança: os mesmos números de safety.py da versão Python. O PerfilCerto
/// nunca aumenta voltagem, potência máxima ou limite de temperatura; só mexe no offset de
/// clock da GPU, dentro da faixa que o driver informa E destes tetos.
/// </summary>
public static class Limits
{
    public const int CoreOffsetCapMhz = 300;
    /// <summary>Passo largo do núcleo até a primeira falha; depois o passo cai pela metade até o fino.</summary>
    public const int CoreCoarseMhz = 30;
    /// <summary>Passo fino do núcleo: 15 MHz é o menor degrau de clock das placas NVIDIA.</summary>
    public const int CoreFineMhz = 15;
    public const int MemOffsetCapMhz = 1000;
    public const int MemCoarseMhz = 100;
    public const int MemFineMhz = 25;
    /// <summary>Margem, em passos finos, abaixo do maior valor aprovado quando a busca achou uma falha.</summary>
    public const int MarginSteps = 2;
    /// <summary>Margem, em passos finos, quando a busca parou no teto sem nenhuma falha.</summary>
    public const int CapMarginSteps = 1;
    public const int GpuTempStopC = 87;
    public const double MemBandwidthDropPct = 1.5;
    public static readonly double[] SweepFractions = { 1.0, 0.9, 0.8, 0.7, 0.6, 0.5, 0.4 };
    public const double SweepSeconds = 30;
    public const double BalancedMinPerf = 0.85;
    public const double EconomyGpuClockFraction = 0.5;

    /// <summary>Temperatura de parada da GPU: 87 °C ou o slowdown do fabricante menos 5 °C.</summary>
    public static int EffectiveGpuTempStop(int? slowdownC) =>
        slowdownC is int s && s > 0 ? Math.Min(GpuTempStopC, s - 5) : GpuTempStopC;

    /// <summary>Offset dentro da faixa do driver e do teto; nunca negativo (não faz underclock).</summary>
    public static int ClampOffset(int value, int driverMin, int driverMax, int cap) =>
        Math.Max(Math.Max(0, driverMin), Math.Min(value, Math.Min(driverMax, cap)));
}
