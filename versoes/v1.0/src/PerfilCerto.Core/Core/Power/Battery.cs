using System;
using System.Collections.Generic;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using PerfilCerto.Hardware;

namespace PerfilCerto.Core;

/// <summary>Estado da bateria agora.</summary>
public sealed record BatteryInfo(int? Percent, bool OnAc, bool Charging, double? RateW, int? DesignMwh, int? FullMwh, int? Cycles)
{
    /// <summary>Capacidade total hoje / capacidade de fábrica.</summary>
    public double? HealthPct => DesignMwh > 0 && FullMwh > 0 ? Math.Round(100.0 * FullMwh.Value / DesignMwh.Value, 1) : null;
}

/// <summary>
/// Limite de carga da bateria pela BIOS da ASUS (o mesmo do MyASUS: 60% máxima vida útil,
/// 80% equilibrado, 100% capacidade total). A BIOS pode esquecer o limite, então ele é
/// reaplicado ao abrir, ao acordar, ao ligar ou tirar da tomada e ao desligar o Windows.
/// </summary>
public static class Battery
{
    public const uint ChargeLimitDevice = 0x00120057;

    public static string PresetName(int pct) => pct switch
    {
        60 => "Máxima vida útil",
        80 => "Equilibrado",
        _ => "Capacidade total",
    };

    /// <summary>null = não deu para perguntar à BIOS agora (não é o mesmo que "não tem").</summary>
    public static bool? Supported(AsusAcpi? asus)
    {
        if (!TestedModel.AsusBasicsAllowed) return false;
        if (asus is null) return null;
        try { return asus.Get(ChargeLimitDevice) >= 0; }
        catch (Exception ex)
        {
            Log.Error("Limite de carga: não deu para perguntar à BIOS se ele existe", ex);
            return null;
        }
    }

    /// <summary>O limite que vale agora: 100 durante a carga completa; null = sem limite ou sem confirmação da BIOS.</summary>
    public static int? LimitInForce(int? limit, bool fullOnce, string? problem) =>
        problem is not null || limit is null ? null : fullOnce ? 100 : limit;

    /// <summary>Só os valores do fabricante: o mais próximo de 60, 80 ou 100.</summary>
    public static int Normalize(int pct) => pct > 90 ? 100 : pct >= 70 ? 80 : 60;

    /// <summary>O acesso à BIOS só é aberto quando o programa abre: tentar de novo sem reabrir não adianta.</summary>
    public const string NoBiosAccess = "O PerfilCerto está sem acesso à BIOS da ASUS.";

    private const string Reopen = "Feche-o pelo ícone perto do relógio (Sair) e abra de novo.";

    private static volatile string? _limitProblem;

    /// <summary>Por que o limite escolhido não está valendo; null = a BIOS aceitou o último pedido (ou nada foi pedido).</summary>
    public static string? LimitProblem => _limitProblem;

    /// <summary>A linha sob o limite de carga. Só diz que o limite vale quando a BIOS o aceitou.</summary>
    public static (string Text, bool Warning) DescribeLimit(bool? supported, int? limit, bool fullOnce, string? problem)
    {
        if (problem is not null && limit is int chosen)          // antes do "não tem": sem acesso à BIOS não dá para saber
            return ((fullOnce ? "A carga até 100% foi pedida" : $"O limite de {chosen}% foi escolhido") + $", mas pode não estar valendo. {problem} " +
                    (problem == NoBiosAccess ? Reopen
                     : "O PerfilCerto tenta de novo ao acordar e ao ligar ou tirar da tomada" +
                       (fullOnce ? "." : "; para tentar já, escolha outro limite e volte a este.")), true);
        if (supported is null && problem == NoBiosAccess) return ($"{problem} {Reopen}", true);
        if (supported is null)
            return ("Não deu para confirmar com a BIOS da ASUS se este notebook tem o limite de carga. O PerfilCerto pergunta de novo a cada minuto.", true);
        if (supported == false) return ("Este notebook não tem o limite de carga da BIOS da ASUS.", false);
        if (limit is not int l)
            return ("Nenhum limite escolhido: o PerfilCerto não mexe na carga (vale o que a BIOS ou o MyASUS deixaram).", false);
        return (fullOnce
            ? $"Carregando até 100% uma vez. Volta para {l}% quando encher ou quando o notebook reiniciar."
            : $"Limite de {l}% ({PresetName(l)}). O PerfilCerto reaplica ao abrir, ao acordar, ao ligar ou tirar da tomada e ao desligar o Windows.", false);
    }

    /// <summary>Aplica o limite guardado (ou 100% durante uma "carga completa uma vez").
    /// Sem limite escolhido, não mexe em nada.</summary>
    public static bool Apply(AsusAcpi? asus, string reason)
    {
        if (!TestedModel.AsusBasicsAllowed) return false;
        var cfg = Config.Load();
        if (cfg.ChargeLimit is not int limit) return false;
        if (asus is null)
        {
            _limitProblem = NoBiosAccess;
            Log.Info($"Limite de carga ({reason}): sem acesso à BIOS da ASUS, nada foi pedido");
            return false;
        }
        int value = cfg.ChargeFullOnce ? 100 : Normalize(limit);
        bool ok;
        try { ok = asus.Set(ChargeLimitDevice, value); }
        catch (Exception ex)
        {
            _limitProblem = $"O pedido à BIOS falhou ({ex.Message}).";
            Log.Error("Limite de carga: falhou", ex);
            return false;
        }
        _limitProblem = ok ? null : "A BIOS recusou o pedido.";
        Log.Info($"Limite de carga {value}% ({reason}){(ok ? "" : ": a BIOS recusou")}");
        return ok;
    }

    /// <summary>Escolhe um novo limite (60, 80 ou 100), grava e aplica.</summary>
    public static bool SetLimit(AsusAcpi? asus, int pct)
    {
        if (!TestedModel.AsusBasicsAllowed) return false;
        int value = Normalize(pct);
        var cfg = Config.Load();
        cfg.ChargeLimit = value;
        cfg.ChargeFullOnce = false;
        cfg.Save();
        // O serviço da ASUS (MyASUS) lê este valor: assim ele não volta o limite antigo.
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\ASUS\ASUS System Control Interface\AsusOptimization\ASUS Keyboard Hotkeys", writable: true);
            key?.SetValue("ChargingRate", value, RegistryValueKind.DWord);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException) { }
        return Apply(asus, "escolhido na janela");
    }

    /// <summary>Carrega até 100% uma vez; volta ao limite ao chegar em 100% ou ao reiniciar.</summary>
    public static bool FullOnce(AsusAcpi? asus, bool on)
    {
        if (!TestedModel.AsusBasicsAllowed) return false;
        var cfg = Config.Load();
        if (cfg.ChargeLimit is null) cfg.ChargeLimit = 100;
        cfg.ChargeFullOnce = on;
        cfg.Save();
        return Apply(asus, on ? "carga completa uma vez" : "fim da carga completa");
    }

    /// <summary>Chamado a cada minuto: termina a carga completa quando a bateria enche.</summary>
    public static bool CheckFullOnce(AsusAcpi? asus)
    {
        var cfg = Config.Load();
        if (!cfg.ChargeFullOnce) return false;
        if (Info().Percent is int p && p >= 99)
        {
            Log.Info("Bateria cheia: a carga completa terminou");
            FullOnce(asus, false);
            return true;
        }
        return false;
    }

    // -- leitura ------------------------------------------------------------------------
    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    /// <summary>Só porcentagem, tomada e carregando (sem WMI): para leituras frequentes.</summary>
    public static (int? Percent, bool Ac, bool Charging) Quick()
    {
        if (!GetSystemPowerStatus(out var s)) return (null, false, false);
        return (s.BatteryLifePercent <= 100 ? s.BatteryLifePercent : null, s.ACLineStatus == 1, (s.BatteryFlag & 8) != 0);
    }

    /// <summary>null = o Windows não sabe se está na tomada (ele responde 255) ou não respondeu.</summary>
    public static bool? OnAc() => GetSystemPowerStatus(out var s) ? ReadAc(s.ACLineStatus) : null;

    public static bool? ReadAc(byte lineStatus) => lineStatus switch { 0 => false, 1 => true, _ => null };

    public static BatteryInfo Info()
    {
        int? pct = null;
        bool ac = false, charging = false;
        if (GetSystemPowerStatus(out var s))
        {
            ac = s.ACLineStatus == 1;
            charging = (s.BatteryFlag & 8) != 0;
            if (s.BatteryLifePercent <= 100) pct = s.BatteryLifePercent;
        }
        int? design = WmiInt("BatteryStaticData", "DesignedCapacity");
        int? full = WmiInt("BatteryFullChargedCapacity", "FullChargedCapacity");
        int? cycles = WmiInt("BatteryCycleCount", "CycleCount");
        double? rate = null;
        if (charging && WmiInt("BatteryStatus", "ChargeRate") is int cr && cr > 0) rate = cr / 1000.0;
        else if (!ac && WmiInt("BatteryStatus", "DischargeRate") is int dr && dr > 0) rate = -dr / 1000.0;
        return new BatteryInfo(pct, ac, charging, rate, design, full, cycles is > 0 ? cycles : null);
    }

    private static int? WmiInt(string cls, string prop)
    {
        try
        {
            return FirstInt(WmiValues(cls, prop));
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException
                                   or InvalidCastException or OverflowException) { }
        return null;
    }

    private static IEnumerable<object?> WmiValues(string cls, string prop)
    {
        using var searcher = new ManagementObjectSearcher(@"root\WMI", $"SELECT {prop} FROM {cls}");
        using var results = searcher.Get();
        foreach (ManagementObject o in results)
            using (o) yield return o[prop];
    }

    /// <summary>O primeiro valor respondido; null = nenhum. Lê até o fim mesmo depois de achar: largar uma consulta
    /// WMI no meio faz o Windows anotar um aviso (5858) no registro WMI-Activity, e isto roda a cada poucos segundos.</summary>
    public static int? FirstInt(IEnumerable<object?> values)
    {
        int? first = null;
        foreach (object? v in values)
            if (first is null && v is not null) first = Convert.ToInt32(v);
        return first;
    }
}
