using System;
using System.Collections.Generic;
using System.Linq;
using PerfilCerto.Hardware;

namespace PerfilCerto.Core.Agent;

/// <summary>
/// O que o agente aceita fazer. Ele roda com administrador, então só faz a lista fechada
/// abaixo, com os mesmos limites do resto do programa: nada de comandos, caminhos de arquivo
/// ou valores livres. Cada função devolve o motivo da recusa, ou null quando pode.
/// </summary>
public static class AgentPolicy
{
    /// <summary>Dispositivos da BIOS que o PerfilCerto lê.</summary>
    public static readonly uint[] AcpiReadable =
    {
        AsusAcpi.PerformanceMode, AsusAcpi.TempCpu, AsusAcpi.TempGpu, AsusAcpi.CpuFan, AsusAcpi.GpuFan,
        AsusAcpi.FanCurveCpu, AsusAcpi.FanCurveGpu, AsusAcpi.GpuEco, AsusAcpi.GpuMux, AsusAcpi.GpuXg,
        AsusAcpi.GpuDisplay, Battery.ChargeLimitDevice,
    };

    /// <summary>Opções do processador que o PerfilCerto grava, com o maior valor aceito.</summary>
    public static readonly IReadOnlyDictionary<Guid, int> PowerSettings = new Dictionary<Guid, int>
    {
        [PowerPlans.BoostMode] = 6, [PowerPlans.MaxState] = 100,
        [PowerPlans.Epp] = 100, [PowerPlans.Epp1] = 100,
        [PowerPlans.Sched] = 5, [PowerPlans.SchedShort] = 5,
        [PowerPlans.FreqMax] = 10_000, [PowerPlans.FreqMax1] = 10_000,
    };

    public const string PlanPrefix = "PerfilCerto";
    public const int LockMinMhz = 200, LockMaxMhz = 4000;

    public static string? CheckAcpi(byte[] call)
    {
        if (call.Length is not (16 or 28)) return "pedido à BIOS com tamanho inesperado";
        uint method = BitConverter.ToUInt32(call, 0);
        uint size = BitConverter.ToUInt32(call, 4);
        uint device = BitConverter.ToUInt32(call, 8);
        if (size != call.Length - 8) return "pedido à BIOS malformado";
        if (!AcpiReadable.Contains(device)) return $"dispositivo da BIOS fora da lista (0x{device:X8})";
        if (method == AsusAcpi.Dsts)
        {
            if (call.Length != 16) return "leitura da BIOS malformada";
            int arg = BitConverter.ToInt32(call, 12);
            bool curve = device is AsusAcpi.FanCurveCpu or AsusAcpi.FanCurveGpu;
            return arg == 0 || (curve && arg is >= 0 and <= 2) ? null : "leitura da BIOS com argumento inesperado";
        }
        if (method != AsusAcpi.Devs) return "método da BIOS desconhecido";
        if (device is AsusAcpi.FanCurveCpu or AsusAcpi.FanCurveGpu)
            return call.Length == 28 && AsusAcpi.DecodeFanCurve(call[12..28]) is not null ? null : "curva de ventoinha inválida";
        if (call.Length != 16) return "gravação na BIOS malformada";
        int value = BitConverter.ToInt32(call, 12);
        return device switch
        {
            AsusAcpi.PerformanceMode => value is >= 0 and <= 2 ? null : "modo da ASUS inválido",
            AsusAcpi.GpuEco => value is 0 or 1 ? null : "valor do modo Eco inválido",
            Battery.ChargeLimitDevice => value is >= 20 and <= 100 ? null : "limite de carga inválido",
            _ => $"gravação não permitida neste dispositivo (0x{device:X8})",
        };
    }

    /// <summary>Offsets de clock: só os dois tipos usados, nunca negativos e até o teto de Limits.</summary>
    public static string? CheckOffset(int clockType, int mhz) => clockType switch
    {
        Nvml.ClockGraphics => mhz is >= 0 and <= Limits.CoreOffsetCapMhz ? null : "offset do núcleo fora do limite",
        Nvml.ClockMem => mhz is >= 0 and <= Limits.MemOffsetCapMhz ? null : "offset da memória fora do limite",
        _ => "tipo de clock desconhecido",
    };

    public static string? CheckLock(int maxMhz) =>
        maxMhz is >= LockMinMhz and <= LockMaxMhz ? null : "limite de clock fora da faixa";

    public static string? CheckPowerWrite(Guid setting, int value) =>
        !PowerSettings.TryGetValue(setting, out int max) ? "opção de energia fora da lista"
        : value < 0 || value > max ? "valor da opção de energia fora da faixa"
        : null;

    /// <summary>Quadros de um programa: só o número dele (0 = parar de medir). 4 é o próprio Windows.</summary>
    public static string? CheckFramesPid(int pid) => pid is 0 or > 4 ? null : "programa inválido para medir";

    public static string? CheckPlanName(string name) =>
        name.StartsWith(PlanPrefix, StringComparison.Ordinal) && name.Length <= 64 && !name.Any(char.IsControl)
            ? null : "nome de plano não permitido";

    /// <summary>Reativar: só serviços da lista segura, e só de volta para automático ou manual.</summary>
    public static string? CheckAsusRestore(IReadOnlyDictionary<string, int> before) =>
        before.All(kv => AsusServices.IsSafe(kv.Key) && kv.Value is AsusServices.Automatic or AsusServices.Manual)
            ? null : "serviço ou tipo de inicialização fora da lista";

    /// <summary>
    /// Valores de máquina (HKLM) dos ajustes do Windows: só estes, só com estes números, ou apagar
    /// (volta ao padrão do Windows). Nada de chaves livres pelo agente.
    /// </summary>
    public static string? CheckMachineValue(string subKey, string name, int? value)
    {
        int[]? allowed = (subKey.ToUpperInvariant(), name) switch
        {
            (@"SYSTEM\CURRENTCONTROLSET\CONTROL\GRAPHICSDRIVERS", "HwSchMode") => new[] { 1, 2 },
            (@"SOFTWARE\POLICIES\MICROSOFT\WINDOWS\PERSONALIZATION", "NoLockScreen") => new[] { 0, 1 },
            (@"SOFTWARE\POLICIES\MICROSOFT\DSH", "AllowNewsAndInterests") => new[] { 0, 1 },
            (@"SOFTWARE\POLICIES\MICROSOFT\WINDOWS\WINDOWSUPDATE", "ExcludeWUDriversInQualityUpdate") => new[] { 0, 1 },
            _ => null,
        };
        if (allowed is null) return "valor do registro fora da lista";
        return value is null || allowed.Contains(value.Value) ? null : "valor não permitido para " + name;
    }
}
