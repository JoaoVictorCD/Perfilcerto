using System;

namespace PerfilCerto.Core;

/// <summary>De quanto em quanto tempo a janela lê os sensores, e onde cada leitura fica no gráfico.</summary>
public static class SensorPace
{
    /// <summary>O que cabe no gráfico, da esquerda para a direita.</summary>
    public static readonly TimeSpan ChartSpan = TimeSpan.FromSeconds(119);

    /// <summary>Com a aba Monitor à vista, a cada segundo; em outra aba ou minimizada, só o bastante para o gráfico não ficar vazio.</summary>
    public static TimeSpan Interval(bool monitorInView) => TimeSpan.FromSeconds(monitorInView ? 1 : 4);

    /// <summary>O relógio da janela bate a cada segundo, com folga: meio segundo a menos já conta.</summary>
    public static bool Due(bool monitorInView, TimeSpan sinceLast) =>
        sinceLast >= Interval(monitorInView) - TimeSpan.FromSeconds(0.5) || sinceLast < TimeSpan.Zero;   // negativo: o relógio do Windows foi acertado

    /// <summary>Posição na largura do gráfico pela hora da leitura: com leituras mais espaçadas, a linha continua certa no tempo.</summary>
    public static double ChartX(TimeSpan age, double width) => width - age / ChartSpan * width;
}
