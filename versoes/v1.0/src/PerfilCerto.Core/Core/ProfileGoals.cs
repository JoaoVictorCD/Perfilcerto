using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace PerfilCerto.Core;

/// <summary>Um critério da nota de um perfil: peso, quanto ele valeu (0 a 1) e o número medido.</summary>
public sealed record GoalCriterion(string Name, double Weight, double Value, string Detail);

/// <summary>
/// A nota de um perfil no objetivo dele (0 a 100). Gate é o mínimo do objetivo: sem ele, o perfil
/// não atinge o objetivo, qualquer que seja a nota.
/// </summary>
public sealed record GoalResult(BenchResult Result, string Goal, int Grade, bool Gate, string GateText, List<GoalCriterion> Criteria)
{
    public string Verdict => !Gate ? "NÃO ATINGIU" : Grade >= 85 ? "ATINGIU" : Grade >= 65 ? "PARCIAL" : "ABAIXO";
}

/// <summary>
/// Critérios de pontuação por tipo de perfil. Cada perfil é julgado pelo que ele promete, não pela
/// pontuação 3D bruta: o Economia não precisa ser rápido, precisa gastar pouco sem ficar lento para
/// coisas simples; o Equilibrado precisa de quase todo o desempenho gastando bem menos; o Desempenho
/// precisa do máximo, sem engasgos e sem passar dos limites de temperatura. O perfil de fábrica com o
/// mesmo nome é julgado pelos mesmos critérios, e por isso os dois dá para comparar.
///
/// Os critérios comparam com o melhor valor da rodada (entre todos os perfis medidos): o melhor
/// naquele quesito vale 1, e os outros, a proporção. Assim a nota não depende de números fixos
/// de um notebook.
/// </summary>
public static class ProfileGoals
{
    /// <summary>Economia: quadros da tarefa leve que precisam sair no tempo (60 FPS).</summary>
    public const double LightOnTimeMinPct = 95;
    /// <summary>
    /// Economia: a conta curta (uns 7 ms no perfil mais rápido) tem que terminar em até dois quadros
    /// de 60 Hz. Assim um clique ainda responde quase na hora, mesmo com o turbo desligado.
    /// </summary>
    public const double ResponseMaxMs = 33.3;
    /// <summary>Equilibrado: pontos mínimos, em % do perfil de maior pontuação.</summary>
    public const double BalancedMinScorePct = 85;
    /// <summary>Temperatura da placa que ainda vale nota cheia; até o limite de parada cai a zero.</summary>
    public const int CoolGpuFullC = 75;

    public static string GoalText(string profile) => profile switch
    {
        ProfileNames.Economia => "Gastar o mínimo, com desempenho aceitável para tarefas simples",
        ProfileNames.Equilibrado => "Quase todo o desempenho gastando bem menos",
        ProfileNames.Desempenho => "O máximo de desempenho, estável e dentro dos limites",
        _ => "",
    };

    /// <summary>Nota de cada resultado que deu certo, no objetivo do perfil dele.</summary>
    public static List<GoalResult> Evaluate(IReadOnlyList<BenchResult> results)
    {
        var ok = results.Where(r => r.Ok && r.Score > 0).ToList();
        var list = new List<GoalResult>();
        foreach (var r in ok)
        {
            var g = Evaluate(r, ok);
            if (g is not null) list.Add(g);
        }
        return list;
    }

    public static GoalResult? Evaluate(BenchResult r, IReadOnlyList<BenchResult> all)
    {
        var inv = CultureInfo.CurrentCulture;
        double? bestLightW = Min(all.Select(x => x.LightW));
        double? bestResponse = Min(all.Select(x => x.ResponseMs));
        double? bestTotalW = Min(all.Select(x => x.TotalW));
        double bestScore = all.Max(x => x.Score);
        double? bestPpw = Max(all.Select(x => x.PointsPerWatt));
        double? bestLow = Max(all.Select(x => (double?)x.LowFps));
        var c = new List<GoalCriterion>();
        bool gate;
        string gateText;

        switch (r.Profile)
        {
            case ProfileNames.Economia:
            {
                bool smooth = r.LightOnTimePct is not double p || p >= LightOnTimeMinPct;
                bool responsive = r.ResponseMs is not double ms || ms <= ResponseMaxMs;
                gate = smooth && responsive;
                gateText = !smooth ? $"a tarefa leve não segurou 60 FPS ({r.LightOnTimePct:0.#}% dos quadros no tempo, mínimo {LightOnTimeMinPct:0}%)"
                    : !responsive ? $"a resposta da CPU levou {r.ResponseMs:0.0} ms (máximo {ResponseMaxMs:0.#} ms, dois quadros a 60 Hz)"
                    : $"fluido para tarefas simples: 60 FPS na tarefa leve e resposta da CPU em {r.ResponseMs:0.0} ms (máximo {ResponseMaxMs:0.#})";
                Add(c, "Consumo na tarefa leve", 0.6, Lower(r.LightW, bestLightW), r.LightW is double lw ? $"{lw.ToString("0.0", inv)} W" : null);
                Add(c, "Consumo em carga", 0.2, Lower(r.TotalW, bestTotalW), r.TotalW is double tw ? $"{tw.ToString("0.0", inv)} W" : null);
                Add(c, "Tempo de resposta", 0.2, Lower(r.ResponseMs, bestResponse), r.ResponseMs is double rm ? $"{rm.ToString("0.0", inv)} ms" : null);
                break;
            }
            case ProfileNames.Equilibrado:
            {
                double pct = bestScore > 0 ? 100 * r.Score / bestScore : 0;
                gate = pct >= BalancedMinScorePct;
                gateText = gate ? $"{pct:0}% da maior pontuação (mínimo {BalancedMinScorePct:0}%)"
                    : $"só {pct:0}% da maior pontuação (mínimo {BalancedMinScorePct:0}%)";
                Add(c, "Eficiência (pontos por watt)", 0.45, Higher(r.PointsPerWatt, bestPpw),
                    r.PointsPerWatt is double e ? $"{e.ToString("0.0", inv)} pts/W" : null);
                Add(c, "Desempenho", 0.35, bestScore > 0 ? r.Score / bestScore : null, $"{r.Score} pontos");
                Add(c, "Consumo na tarefa leve", 0.1, Lower(r.LightW, bestLightW), r.LightW is double lw ? $"{lw.ToString("0.0", inv)} W" : null);
                Add(c, "Temperatura da placa", 0.1, Cool(r), r.GpuTemp is int t ? $"{t} °C" : null);
                break;
            }
            case ProfileNames.Desempenho:
            {
                bool hot = r.Reason.Length > 0;              // uma passada parou pelo calor
                gate = !hot;
                gateText = hot ? $"uma passada parou pelo calor ({r.Reason})" : "terminou todas as passadas sem artefato e sem parar pelo calor";
                Add(c, "Pontuação", 0.65, bestScore > 0 ? r.Score / bestScore : null, $"{r.Score} pontos");
                Add(c, "1% mais lentos (engasgos)", 0.2, Higher(r.LowFps, bestLow), $"{r.LowFps.ToString("0.0", inv)} FPS");
                Add(c, "Folga de temperatura", 0.15, Cool(r), r.GpuTemp is int t ? $"{t} °C" : null);
                break;
            }
            default:
                return null;
        }

        double weight = c.Sum(x => x.Weight);              // critério sem dado (relatório antigo) sai da conta
        int grade = weight > 0 ? (int)Math.Round(100 * c.Sum(x => x.Weight * x.Value) / weight) : 0;
        return new GoalResult(r, GoalText(r.Profile), grade, gate, gateText, c);
    }

    /// <summary>Por perfil: o do PerfilCerto contra o de fábrica, no objetivo daquele perfil.</summary>
    public static string Summary(IReadOnlyList<GoalResult> goals)
    {
        var parts = new List<string>();
        foreach (var name in ProfileNames.Main)
        {
            var own = goals.FirstOrDefault(g => g.Result.Profile == name && g.Result.Source != Config.SourceFactory);
            var factory = goals.FirstOrDefault(g => g.Result.Profile == name && g.Result.Source == Config.SourceFactory);
            if (own is null && factory is null) continue;
            string s = $"{ProfileNames.Display(name)}: " + string.Join(" x ",
                new[] { own, factory }.Where(g => g is not null).Select(g => $"{g!.Result.Label} {g.Grade} ({g.Verdict.ToLowerInvariant()})"));
            parts.Add(s);
        }
        return parts.Count == 0 ? "" : "Notas por objetivo: " + string.Join("; ", parts) + ".";
    }

    private static void Add(List<GoalCriterion> list, string name, double weight, double? value, string? detail)
    {
        if (value is double v && detail is not null) list.Add(new GoalCriterion(name, weight, Math.Clamp(v, 0, 1), detail));
    }

    private static double? Lower(double? value, double? best) =>
        value is double v && v > 0 && best is double b && b > 0 ? b / v : null;

    private static double? Higher(double? value, double? best) =>
        value is double v && best is double b && b > 0 ? v / b : null;

    /// <summary>1 até 75 °C; cai em linha reta até zero no limite em que o teste para.</summary>
    private static double? Cool(BenchResult r)
    {
        if (r.GpuTemp is not int t) return null;
        int stop = r.GpuStopC ?? Limits.GpuTempStopC;
        if (t <= CoolGpuFullC) return 1;
        return stop > CoolGpuFullC ? Math.Max(0, (double)(stop - t) / (stop - CoolGpuFullC)) : 0;
    }

    private static double? Min(IEnumerable<double?> v)
    {
        var x = v.Where(a => a is > 0).ToList();
        return x.Count > 0 ? x.Min() : null;
    }

    private static double? Max(IEnumerable<double?> v)
    {
        var x = v.Where(a => a is > 0).ToList();
        return x.Count > 0 ? x.Max() : null;
    }
}
