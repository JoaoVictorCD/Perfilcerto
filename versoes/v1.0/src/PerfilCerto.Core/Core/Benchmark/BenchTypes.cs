using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using PerfilCerto.Hardware;

namespace PerfilCerto.Core;

/// <summary>Resultado de um perfil na pontuação 3D (uma passada, ou a média da ida e da volta).</summary>
public sealed class BenchResult
{
    [JsonPropertyName("perfil")] public string Profile { get; set; } = "";
    [JsonPropertyName("fonte")] public string Source { get; set; } = "";
    [JsonPropertyName("rotulo")] public string Label { get; set; } = "";
    [JsonPropertyName("placa")] public string Adapter { get; set; } = "";
    [JsonPropertyName("pontos")] public int Score { get; set; }
    [JsonPropertyName("pontos_graficos")] public int GraphicsScore { get; set; }
    [JsonPropertyName("pontos_cpu")] public int CpuScore { get; set; }
    [JsonPropertyName("fps_gt1")] public double Gt1Fps { get; set; }
    [JsonPropertyName("fps_gt2")] public double Gt2Fps { get; set; }
    /// <summary>Os 1% quadros mais lentos, o pior dos dois testes gráficos.</summary>
    [JsonPropertyName("fps_1pct")] public double LowFps { get; set; }
    [JsonPropertyName("gpu_w")] public double? GpuW { get; set; }
    /// <summary>A placa medida não informa o consumo: a soma com a CPU fica sem dado, em vez de mostrar só a CPU.</summary>
    [JsonPropertyName("consumo_da_placa_desconhecido")] public bool GpuPowerUnknown { get; set; }
    [JsonPropertyName("cpu_w")] public double? CpuW { get; set; }
    [JsonPropertyName("gpu_temp")] public int? GpuTemp { get; set; }
    [JsonPropertyName("cpu_temp")] public int? CpuTemp { get; set; }
    [JsonPropertyName("gpu_mhz")] public int? GpuMhz { get; set; }
    [JsonPropertyName("gpu_uso")] public int? GpuUtil { get; set; }
    [JsonPropertyName("cpu_teste_w")] public double? CpuTestW { get; set; }
    [JsonPropertyName("passadas")] public int Passes { get; set; } = 1;
    /// <summary>Diferença entre a ida e a volta, em % dos pontos (null com uma passada só).</summary>
    [JsonPropertyName("margem_pct")] public double? MarginPct { get; set; }
    /// <summary>Tarefa leve (60 FPS travados a 1280x720 + uma conta curta da CPU a cada meio segundo): consumo total.</summary>
    [JsonPropertyName("leve_w")] public double? LightW { get; set; }
    /// <summary>% dos quadros da tarefa leve prontos dentro de 1/60 s.</summary>
    [JsonPropertyName("leve_no_tempo_pct")] public double? LightOnTimePct { get; set; }
    /// <summary>Tempo de resposta: quanto a CPU leva para uma conta curta (mediana), em ms. Menor é melhor.</summary>
    [JsonPropertyName("resposta_ms")] public double? ResponseMs { get; set; }
    /// <summary>Temperaturas no começo da medição, depois da espera para esfriar.</summary>
    [JsonPropertyName("inicio_gpu_c")] public int? StartGpuC { get; set; }
    [JsonPropertyName("inicio_cpu_c")] public int? StartCpuC { get; set; }
    /// <summary>A temperatura em que o teste para (limite de desaceleração da NVIDIA menos 2 °C).</summary>
    [JsonPropertyName("gpu_parada_c")] public int? GpuStopC { get; set; }
    [JsonPropertyName("ok")] public bool Ok { get; set; }
    /// <summary>Por que falhou; num perfil que deu certo, um aviso (por exemplo, uma passada parada pelo calor).</summary>
    [JsonPropertyName("motivo")] public string Reason { get; set; } = "";
    [JsonPropertyName("parada_por_temperatura")] public bool HeatStop { get; set; }
    [JsonPropertyName("monitoramento")] public List<Render3DSecond> Monitor { get; set; } = new();

    /// <summary>CPU + placa de vídeo nos testes gráficos (na integrada, o consumo dela já está no da CPU).</summary>
    [JsonIgnore] public double? TotalW => GpuPowerUnknown || (CpuW is null && GpuW is null) ? null : (CpuW ?? 0) + (GpuW ?? 0);
    /// <summary>Pontos gráficos por watt: a eficiência.</summary>
    [JsonIgnore] public double? PointsPerWatt => TotalW is double w && w > 0 ? Math.Round(GraphicsScore / w, 1) : null;
}

/// <summary>
/// Durações de cada fase, em segundos. Settle: espera fixa depois da troca (modo da ASUS, ventoinhas
/// e placa assentarem); CoolMax: o máximo de espera para esfriar antes de medir.
/// </summary>
public sealed record BenchTimes(double Light, double Warmup, double Graphics, double Cpu, int Passes, double Settle, double CoolMax)
{
    public static readonly BenchTimes Fast = new(12, 8, 12, 8, 1, 10, 60);
    public static readonly BenchTimes Full = new(15, 12, 20, 10, 2, 10, 120);
    /// <summary>Segundos por perfil (estimativa): troca, espera, metade do máximo para esfriar e os testes.</summary>
    public double PerProfile => Passes * (3 + Settle + CoolMax / 2 + Light + Warmup + 2 * Graphics + Cpu);
}

/// <summary>Um loop do teste de estresse.</summary>
public sealed record StressLoop(
    [property: JsonPropertyName("loop")] int Number,
    [property: JsonPropertyName("pontos")] int Score,
    [property: JsonPropertyName("fps_gt1")] double Gt1Fps,
    [property: JsonPropertyName("fps_gt2")] double Gt2Fps,
    [property: JsonPropertyName("gpu_c")] int GpuTemp,
    [property: JsonPropertyName("gpu_w")] double GpuW,
    [property: JsonPropertyName("mhz")] int GpuMhz);

/// <summary>Resultado do teste de estresse.</summary>
public sealed class Stress3DResult
{
    public const double PassPct = 97;
    public string Label { get; set; } = "";
    public string Adapter { get; set; } = "";
    public int LoopsPlanned { get; set; }
    public List<StressLoop> Loops { get; } = new();
    public bool Ok { get; set; } = true;
    public string Reason { get; set; } = "";

    /// <summary>Pior loop / melhor loop, em %: a "estabilidade de quadros" do 3DMark.</summary>
    public double? StabilityPct => Loops.Count == 0 || Loops.Max(l => l.Score) <= 0 ? null
        : Math.Round(100.0 * Loops.Min(l => l.Score) / Loops.Max(l => l.Score), 1);

    /// <summary>Parou porque a temperatura deixou de ser lida: interrompido, não reprovado. Sai do motivo, que vai no relatório.</summary>
    public bool HeatLost => !Ok && Reason.EndsWith(HeatGuard.LostText, StringComparison.Ordinal);

    public bool Passed => Ok && Loops.Count == LoopsPlanned && StabilityPct >= PassPct;
}
