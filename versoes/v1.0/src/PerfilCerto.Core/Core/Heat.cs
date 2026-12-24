namespace PerfilCerto.Core;

public enum HeatLevel { Normal, Warm, Hot }

/// <summary>
/// Quando a temperatura muda de cor no Monitor. É só um aviso na tela: não controla ventoinha nem limite.
/// </summary>
public static class Heat
{
    /// <summary>CPU: escolha do projeto, para o aviso não acender nos picos curtos do turbo.</summary>
    public const int CpuWarmC = 85, CpuHotC = 95;
    /// <summary>GPU: as curvas do Equilibrado estabilizam a placa perto de 80 °C; em 87 °C ela já segura o clock.</summary>
    public const int GpuWarmC = 80, GpuHotC = Limits.GpuTempStopC;

    public static HeatLevel Cpu(int? tempC) => Level(tempC, CpuWarmC, CpuHotC);
    public static HeatLevel Gpu(int? tempC) => Level(tempC, GpuWarmC, GpuHotC);

    /// <summary>O que as cores querem dizer (aparece ao passar o mouse na temperatura).</summary>
    public static string Explain(int warmC, int hotC) =>
        $"Laranja: a partir de {warmC} °C, quente.\nVermelho: a partir de {hotC} °C, muito quente. Confira se as saídas de ar estão livres.\n" +
        "A cor é só um aviso: ela não muda ventoinhas nem limites.";

    private static HeatLevel Level(int? tempC, int warmC, int hotC) =>
        tempC >= hotC ? HeatLevel.Hot : tempC >= warmC ? HeatLevel.Warm : HeatLevel.Normal;   // sem leitura: normal
}
