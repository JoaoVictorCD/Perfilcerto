using System.Text.Json.Serialization;

namespace PerfilCerto.Core;

/// <summary>Uma medição da CPU (nomes da versão Python).</summary>
public sealed class CpuCurvePoint
{
    [JsonPropertyName("medida")] public string Kind { get; set; } = "modo";
    [JsonPropertyName("limite")] public int Mode { get; set; }
    [JsonPropertyName("rotulo")] public string Label { get; set; } = "";
    [JsonPropertyName("rate")] public double Rate { get; set; }
    [JsonPropertyName("watts")] public double? Watts { get; set; }
    [JsonPropertyName("temp")] public int? Temp { get; set; }
    [JsonPropertyName("mhz")] public int? Mhz { get; set; }
    [JsonPropertyName("temp_inicio")] public int? StartTemp { get; set; }
    [JsonPropertyName("valido")] public bool Valid { get; set; } = true;
    [JsonPropertyName("perf_pct")] public double? PerfPct { get; set; }
    [JsonPropertyName("consumo_pct")] public double? PowerPct { get; set; }
    [JsonPropertyName("eff")] public double? Eff { get; set; }
    /// <summary>Trabalho do núcleo mais lento / do mais rápido (1 = carga igual em todos).</summary>
    [JsonPropertyName("equilibrio_nucleos")] public double? Balance { get; set; }
}
