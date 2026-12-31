using System.Collections.Generic;

namespace PerfilCerto.Hardware;

/// <summary>Resultado de uma rodada do teste 3D.</summary>
public sealed class Render3DResult
{
    public bool Ok { get; set; } = true;
    /// <summary>"", "artefato", "driver" ou "temperatura".</summary>
    public string Reason { get; set; } = "";
    public string Adapter { get; set; } = "";
    public Render3DScene Scene { get; set; }
    public int Frames { get; set; }
    public double AvgFps { get; set; }
    /// <summary>FPS dos 1% quadros mais lentos (o que se sente como engasgo).</summary>
    public double LowFps { get; set; }
    public int Checks { get; set; }
    public int Artifacts { get; set; }
    public int MaxGpuTemp { get; set; }
    public int MaxCoreMhz { get; set; }
    public int AvgCoreMhz { get; set; }
    public int AvgUtilPct { get; set; }
    public double AvgGpuW { get; set; }
    public List<Render3DSecond> Seconds { get; } = new();
    public string Detail { get; set; } = "";
}
