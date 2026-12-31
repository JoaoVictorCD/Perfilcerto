using System;
using System.Text.Json.Nodes;

namespace PerfilCerto.Core;

/// <summary>
/// A mensagem do canal de estado, versão 1. Campos que o PerfilCerto não sabe agora saem como
/// null (por exemplo, a GPU desligada no modo Eco não tem temperatura). Quem lê deve ignorar
/// campos que não conhece: versões novas só acrescentam.
/// </summary>
public static class StatusSnapshot
{
    public const int Version = 1;

    public static JsonObject Build(string programVersion, Reading? r, string? profile, string source, string? switching,
                                   string? test, (int? Percent, bool Ac, bool Charging) power, int? chargeLimit)
    {
        string gpuState = Reading.GpuState(r);
        return new JsonObject
        {
            ["v"] = Version,
            ["programa"] = "PerfilCerto",
            ["versao"] = programVersion,
            ["hora"] = (r?.Time ?? DateTime.Now).ToString("yyyy-MM-ddTHH:mm:ss"),
            ["perfil"] = profile,
            ["perfil_nome"] = profile is null ? null : ProfileNames.Label(profile, source),
            ["fonte"] = source,
            ["trocando_para"] = switching,
            ["teste"] = test,
            ["energia"] = new JsonObject
            {
                ["tomada"] = power.Ac, ["bateria"] = power.Percent, ["carregando"] = power.Charging, ["limite"] = chargeLimit,
            },
            ["cpu"] = new JsonObject
            {
                ["temp"] = r?.CpuTemp, ["uso"] = Round(r?.CpuUtil), ["mhz"] = r?.CpuMhz, ["w"] = Round(r?.CpuW),
            },
            ["gpu"] = new JsonObject
            {
                ["estado"] = gpuState, ["temp"] = r?.GpuTemp, ["uso"] = r?.GpuUtil, ["mhz"] = r?.GpuMhz, ["w"] = Round(r?.GpuW),
                ["vram_mb"] = r?.Vram?.UsedMb, ["vram_total_mb"] = r?.Vram?.TotalMb,
            },
            ["ventoinhas"] = new JsonObject { ["cpu"] = r?.FanCpuRpm, ["gpu"] = r?.FanGpuRpm },
            ["ram"] = new JsonObject { ["usada_mb"] = r?.Ram?.UsedMb, ["total_mb"] = r?.Ram?.TotalMb },
        };
    }

    private static double? Round(double? v) => v is double d ? Math.Round(d, 1) : null;
}
