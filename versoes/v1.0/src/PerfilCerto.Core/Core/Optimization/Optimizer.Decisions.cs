using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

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
        "curva" => "Placa de vídeo na curva da CPU",
        _ => phase,
    };

    /// <summary>
    /// Só um ajuste que passou por todos os testes, ou a placa que não aceita ajuste, troca os perfis. Nos outros
    /// casos eles ficam como estavam.
    /// </summary>
    public static bool SavesProfiles(string status) => status is "ok" or "sem-suporte";

    /// <summary>
    /// A confirmação 3D: testa os valores finais e recua até passar. Só devolve "ok" para o que foi aprovado (ou sem
    /// ajuste nenhum, ou sem 3D desde o começo); esgotadas as tentativas, "instavel".
    /// </summary>
    /// <param name="test">Testa um valor: "ok", "temperatura", "sem-temperatura", "cancelado", "sem-3d" ou o defeito.</param>
    public static (int Core, int Mem, string Status) ConfirmWithBackoff(int core, int mem, int attempts, Checkpoint cp,
                                                                        Func<int, int, string> test, Action<string> log)
    {
        string turn = "core";
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            string result = test(core, mem);
            if (result is "ok" or "temperatura" or "sem-temperatura" or "cancelado") return (core, mem, result);
            if (result == "sem-3d") return (core, mem, attempt == 0 ? "ok" : "instavel");
            cp.Reject("render3d", core, mem);
            turn = Tuner.StepDown(ref core, ref mem, turn);
            log($"  Recuando para núcleo +{core}, memória +{mem}.");
            if (core == 0 && mem == 0) return (core, mem, "ok");
        }
        return (core, mem, "instavel");
    }

    /// <summary>A varredura usa os valores finais: se um ponto falha, eles não servem, mesmo já confirmados.</summary>
    public static string SweepStatus(IEnumerable<SweepPoint> points) => points.FirstOrDefault(p => !p.Ok) switch
    {
        null => "ok",
        { Reason: "temperatura" or "sem-temperatura" } p => p.Reason,
        _ => "instavel",
    };

    /// <summary>Anota a falha de um teste depois da confirmação, para a próxima tentativa recuar. Devolve o resultado final.</summary>
    public static string AfterFailure(string status, string phase, int core, int mem, Checkpoint cp)
    {
        if (status != "instavel") return status;
        if (core == 0 && mem == 0) return "instavel-de-fabrica";
        cp.Reject(phase, core, mem);
        return status;
    }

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
