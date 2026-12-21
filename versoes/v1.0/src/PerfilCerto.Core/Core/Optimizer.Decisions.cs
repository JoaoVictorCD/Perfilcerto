using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using PerfilCerto.Hardware;

namespace PerfilCerto.Core;

/// <summary>As decisões da otimização, sem hardware: nome das fases, limites de clock e perfis gravados (testadas em PerfilCerto.Tests).</summary>
public static partial class Optimizer
{
    public static string PhaseName(string phase) => phase switch
    {
        "baseline" => "Clock de fábrica",
        "core" => "Núcleo",
        "mem" => "Memória",
        "confirm" => "Confirmação",
        "eficiencia" => "Eficiência",
        "cpu" => "Curva da CPU",
        "render3d" => "Confirmação 3D",
        _ => phase,
    };

    /// <summary>Escolhe os limites de clock do Economia e do Equilibrado (0 = sem limite).</summary>
    public static (int Economy, int Balanced, string Why) ChooseCaps(List<SweepPoint> points, double minPerf = Limits.BalancedMinPerf)
    {
        var ok = points.Where(p => p.Ok && p.Rate > 0 && p.Watts > 0).ToList();
        var reference = ok.FirstOrDefault(p => p.Frac == 1.0);
        if (reference is null) return (0, 0, "Sem medição no clock máximo: limites calculados por regra.");
        foreach (var p in ok)
        {
            p.PerfPct = Math.Round(100 * p.Rate / reference.Rate, 1);
            p.Eff = Math.Round(p.Rate / p.Watts, 4);
        }
        // Equilibrado: o mais eficiente entre os que entregam ao menos minPerf do máximo (empate: o mais rápido).
        var best = ok.Where(p => p.Rate >= minPerf * reference.Rate)
                     .OrderByDescending(p => p.Eff).ThenByDescending(p => p.Frac).First();
        // Economia: o ponto mais eficiente da curva inteira (empate: o mais baixo).
        var eco = ok.OrderByDescending(p => p.Eff).ThenBy(p => p.Frac).First();
        if (eco.Frac > best.Frac) eco = best;
        string why = string.Format(CultureInfo.GetCultureInfo("pt-BR"),
            "Equilibrado: {0:0}% do desempenho máximo com {1:0}% do consumo. Economia: {2:0}% com {3:0}% (o ponto mais eficiente).",
            best.PerfPct, 100 * best.Watts / reference.Watts, eco.PerfPct, 100 * eco.Watts / reference.Watts);
        return (eco.Frac < 1.0 ? eco.Cap : 0, best.Frac < 1.0 ? best.Cap : 0, why);
    }

    public static (int Economy, int Balanced) FallbackCaps(int maxClock) =>
        maxClock <= 0 ? (0, 0) : ((int)(maxClock * Limits.EconomyGpuClockFraction), (int)(maxClock * Limits.BalancedMinPerf));

    /// <summary>Os perfis com os offsets e limites novos. A parte da CPU dos perfis existentes fica.</summary>
    public static Dictionary<string, Profile> BuildProfiles(Dictionary<string, Profile> existing, int core, int mem, int ecoCap, int balCap)
    {
        var caps = new Dictionary<string, int>
        {
            [ProfileNames.Economia] = ecoCap, [ProfileNames.Equilibrado] = balCap, [ProfileNames.Desempenho] = 0,
        };
        var result = new Dictionary<string, Profile>();
        foreach (string name in ProfileNames.Main)
        {
            var p = existing.TryGetValue(name, out var old) ? old.Clone() : DefaultProfile(name);
            p.Name = name;
            p.CoreOffset = core;
            p.MemOffset = mem;
            p.GpuClockCapMhz = caps[name];
            if (name == ProfileNames.Equilibrado && p.FanCpu is null && p.FanGpu is null)
            {
                p.FanCpu = Fans.BalancedCpu();
                p.FanGpu = Fans.BalancedGpu();
            }
            result[name] = p;
        }
        return result;
    }

    /// <summary>A parte da CPU de cada perfil, igual à versão Python (CPU_POLICY).</summary>
    public static Profile DefaultProfile(string name) => name switch
    {
        ProfileNames.Economia => new Profile { Name = name, BoostMode = 0, Epp = 80, Sched = 4, AsusMode = AsusModes.Silent },
        ProfileNames.Desempenho => new Profile { Name = name, BoostMode = 2, Epp = 0, Sched = 5, AsusMode = AsusModes.Turbo },
        _ => new Profile { Name = name, BoostMode = 4, Epp = 50, Sched = 5, AsusMode = AsusModes.Balanced },
    };
}
