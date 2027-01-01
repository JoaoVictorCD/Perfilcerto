using System.Text.Json.Serialization;

namespace PerfilCerto.Core;

/// <summary>Resultado de um teste de estresse (campos com os nomes da versão Python).</summary>
public sealed class Outcome
{
    [JsonPropertyName("ok")] public bool Ok { get; set; }
    [JsonPropertyName("reason")] public string Reason { get; set; } = "";
    [JsonPropertyName("bandwidth_gbps")] public double? BandwidthGbps { get; set; }
    [JsonPropertyName("max_gpu_temp")] public int MaxGpuTemp { get; set; }
    [JsonPropertyName("max_core_mhz")] public int MaxCoreMhz { get; set; }
    [JsonPropertyName("alu_rate")] public double AluRate { get; set; }
    [JsonPropertyName("avg_power_w")] public double AvgPowerW { get; set; }

    /// <summary>Parou por calor ou por falta da leitura: o ajuste não foi aprovado nem reprovado.</summary>
    [JsonIgnore] public bool Interrupted => Reason is "temperatura" or "sem-temperatura";

    public Outcome() { }
    public Outcome(bool ok, string reason = "", double? band = null, int temp = 0)
    {
        Ok = ok; Reason = reason; BandwidthGbps = band; MaxGpuTemp = temp;
    }
}
