using System.Collections.Generic;

namespace PerfilCerto.Hardware;

/// <summary>Resultado de uma rodada do estresse da GPU.</summary>
public sealed class StressResult
{
    public bool Ok { get; set; } = true;
    /// <summary>"", "erro-calculo", "erro-memoria", "driver", "temperatura", "sem-temperatura" ou "banda".</summary>
    public string Reason { get; set; } = "";
    public int AluRuns { get; set; }
    public long MemErrors { get; set; }
    public double? BandwidthGbps { get; set; }
    public int MaxGpuTemp { get; set; }
    public double MaxPowerW { get; set; }
    public int MaxCoreMhz { get; set; }
    /// <summary>Rodadas de cálculo por segundo (o desempenho).</summary>
    public double AluRate { get; set; }
    /// <summary>Consumo médio da GPU durante o teste (sem os 3 s iniciais).</summary>
    public double AvgPowerW { get; set; }
    public List<string> Details { get; } = new();
}
