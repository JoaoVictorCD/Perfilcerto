using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;
using PerfilCerto.Hardware;

namespace PerfilCerto.Core;

/// <summary>Um ponto da varredura de eficiência (nomes da versão Python).</summary>
public sealed class SweepPoint
{
    [JsonPropertyName("frac")] public double Frac { get; set; }
    [JsonPropertyName("cap")] public int Cap { get; set; }
    [JsonPropertyName("ok")] public bool Ok { get; set; }
    [JsonPropertyName("reason")] public string Reason { get; set; } = "";
    [JsonPropertyName("clock")] public int Clock { get; set; }
    [JsonPropertyName("rate")] public double Rate { get; set; }
    [JsonPropertyName("watts")] public double Watts { get; set; }
    [JsonPropertyName("temp")] public int Temp { get; set; }
    [JsonPropertyName("perf_pct")] public double? PerfPct { get; set; }
    [JsonPropertyName("eff")] public double? Eff { get; set; }
}

/// <summary>O que a janela recebe enquanto a otimização roda.</summary>
public sealed record OptimizeProgress(string Phase, string Status, TuneStep? Step = null, SweepPoint? Point = null,
                                      CpuCurvePoint? CpuPoint = null);

public sealed class OptimizeOutcome
{
    public string Result { get; set; } = "erro";
    public string Message { get; set; } = "";
    public string Folder { get; set; } = "";
    public int CoreOffset { get; set; }
    public int MemOffset { get; set; }
    public int EconomyCap { get; set; }
    public int BalancedCap { get; set; }
    /// <summary>Os perfis foram gravados: falta aplicar o perfil ApplyProfile.</summary>
    public bool ProfilesSaved { get; set; }
    public string ApplyProfile { get; set; } = ProfileNames.Equilibrado;
    /// <summary>Resumo da curva da CPU, quando ela rodou.</summary>
    public string CpuMessage { get; set; } = "";
}
