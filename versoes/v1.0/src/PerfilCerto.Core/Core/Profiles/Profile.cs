using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace PerfilCerto.Core;

/// <summary>Um perfil: os mesmos campos (e os mesmos nomes no config.json) da
/// versão em Python, para as duas lerem os perfis uma da outra.</summary>
public sealed class Profile
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";

    /// <summary>Modo de turbo da CPU (PERFBOOSTMODE): 0 desligado, 2 agressivo, 4 eficiente agressivo.</summary>
    [JsonPropertyName("boost_mode")] public int BoostMode { get; set; } = 4;
    /// <summary>Preferência de energia (EPP), 0 = desempenho, 100 = economia.</summary>
    [JsonPropertyName("epp")] public int Epp { get; set; } = 50;
    /// <summary>Agendamento em processadores híbridos (núcleos P e E).</summary>
    [JsonPropertyName("sched")] public int Sched { get; set; } = 5;

    [JsonPropertyName("core_offset")] public int CoreOffset { get; set; }
    [JsonPropertyName("mem_offset")] public int MemOffset { get; set; }
    /// <summary>Clock máximo da GPU em MHz (0 = sem limite).</summary>
    [JsonPropertyName("gpu_clock_cap_mhz")] public int GpuClockCapMhz { get; set; }

    /// <summary>Modo da ASUS: 0 Equilibrado, 1 Turbo, 2 Silencioso (null = não usa).</summary>
    [JsonPropertyName("asus_mode")] public int? AsusMode { get; set; }

    // v0.4.1: não são mais usados (a BIOS manteve o limite). Ficam para ler perfis antigos.

    /// <summary>Clock máximo da CPU pelo plano de energia (0 = sem limite).</summary>
    [JsonPropertyName("cpu_freq_cap_mhz")] public int CpuFreqCapMhz { get; set; }
    /// <summary>GUID do plano de energia do Windows deste perfil.</summary>
    [JsonPropertyName("scheme_guid")] public string SchemeGuid { get; set; } = "";

    /// <summary>Curvas de ventoinha (só no perfil Manual): 8 pontos [temperatura °C, velocidade %].</summary>
    [JsonPropertyName("fan_cpu")] public List<int[]>? FanCpu { get; set; }
    [JsonPropertyName("fan_gpu")] public List<int[]>? FanGpu { get; set; }

    public Profile Clone() => (Profile)MemberwiseClone();
}
