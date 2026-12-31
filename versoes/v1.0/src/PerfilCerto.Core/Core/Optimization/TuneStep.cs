using System.Text.Json.Serialization;

namespace PerfilCerto.Core;

/// <summary>Um passo testado: fase, offsets e o resultado.</summary>
public sealed class TuneStep
{
    [JsonPropertyName("fase")] public string Phase { get; set; } = "";
    [JsonPropertyName("core")] public int Core { get; set; }
    [JsonPropertyName("mem")] public int Mem { get; set; }
    [JsonPropertyName("ok")] public bool Ok { get; set; }
    [JsonPropertyName("reason")] public string Reason { get; set; } = "";
    [JsonPropertyName("bandwidth_gbps")] public double? BandwidthGbps { get; set; }
    [JsonPropertyName("max_gpu_temp")] public int MaxGpuTemp { get; set; }
    [JsonPropertyName("max_core_mhz")] public int MaxCoreMhz { get; set; }
    [JsonPropertyName("alu_rate")] public double AluRate { get; set; }
    [JsonPropertyName("avg_power_w")] public double AvgPowerW { get; set; }

    public static TuneStep From(string phase, int core, int mem, Outcome o) => new()
    {
        Phase = phase, Core = core, Mem = mem, Ok = o.Ok, Reason = o.Reason, BandwidthGbps = o.BandwidthGbps,
        MaxGpuTemp = o.MaxGpuTemp, MaxCoreMhz = o.MaxCoreMhz, AluRate = o.AluRate, AvgPowerW = o.AvgPowerW,
    };
}
