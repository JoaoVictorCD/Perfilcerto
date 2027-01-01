using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace PerfilCerto.Core;

/// <summary>
/// A conta da pontuação 3D, no estilo do 3DMark (Time Spy): pontos gráficos = média harmônica do FPS
/// dos dois testes vezes uma constante; final = média harmônica ponderada (85% gráficos, 15% CPU),
/// que premia subir o lado mais fraco. Também a ordem dos perfis, a junção das passadas, o vencedor
/// e o limite de temperatura. Só contas: nada aqui mexe em hardware nem em arquivo.
/// </summary>
public static class BenchScore
{
    public const double GraphicsConstant = 40, CpuConstant = 1, GraphicsWeight = 0.85, CpuWeight = 0.15;

    /// <summary>
    /// Onde a pontuação e o estresse param pelo calor. Os 87 °C da otimização servem para quando o
    /// PerfilCerto está procurando clock; aqui a placa roda em ajustes já aprovados, como num jogo, e
    /// 87 °C é só o alvo em que ela mesma segura o clock. O limite do fabricante é a temperatura de
    /// desaceleração que a NVIDIA informa: o teste para 2 °C antes dela (entre 87 e 95 °C).
    /// </summary>
    public static int GpuTempStop(int? slowdownC) =>
        slowdownC is int s && s > 0 ? Math.Clamp(s - 2, Limits.GpuTempStopC, 95) : Limits.GpuTempStopC;

    public static int GraphicsPoints(double gt1, double gt2) =>
        gt1 <= 0 || gt2 <= 0 ? 0 : (int)Math.Round(GraphicsConstant * 2 / (1 / gt1 + 1 / gt2));

    public static int CpuPoints(double mips) => mips <= 0 ? 0 : (int)Math.Round(CpuConstant * mips);

    public static int TotalPoints(int graphics, int cpu) =>
        graphics <= 0 || cpu <= 0 ? 0 : (int)Math.Round((GraphicsWeight + CpuWeight) / (GraphicsWeight / graphics + CpuWeight / cpu));

    /// <summary>
    /// A ordem dos perfis: cada perfil do PerfilCerto ao lado do de fábrica, alternando quem vai
    /// primeiro, para nenhum lado pegar sempre o notebook mais frio. Na segunda passada a ordem
    /// inteira se inverte.
    /// </summary>
    public static List<(string Source, string Profile)> Plan(IReadOnlyList<string> profiles, bool own, bool factory, int passes)
    {
        var one = new List<(string, string)>();
        for (int i = 0; i < profiles.Count; i++)
        {
            var pair = new List<(string, string)>();
            if (own) pair.Add((Config.SourcePerfilCerto, profiles[i]));
            if (factory) pair.Add((Config.SourceFactory, profiles[i]));
            if (i % 2 == 1) pair.Reverse();
            one.AddRange(pair);
        }
        var plan = new List<(string, string)>(one);
        for (int p = 1; p < passes; p++)
        {
            one.Reverse();
            plan.AddRange(one);
        }
        return plan;
    }

    /// <summary>Vale medir de novo? Uma falha que não seja o calor já decide o resultado (Combine).</summary>
    public static bool AnotherPass(IReadOnlyList<BenchResult> runs, int passes) =>
        runs.Count < passes && runs.All(r => r.Ok || r.HeatStop);

    /// <summary>
    /// Junta as passadas de um perfil: médias, e a diferença entre elas como margem de erro. Artefato
    /// ou driver numa passada derruba o perfil; uma passada parada só pelo calor fica de fora, com aviso.
    /// </summary>
    public static BenchResult Combine(IReadOnlyList<BenchResult> all)
    {
        if (all.Count == 1) return all[0];
        var bad = all.FirstOrDefault(r => !r.Ok && !r.HeatStop);
        if (bad is not null) return bad;
        var runs = all.Where(r => r.Ok).ToList();
        if (runs.Count == 0) return all[0];
        if (runs.Count == 1)
        {
            var hot = all.First(r => !r.Ok);
            runs[0].Reason = $"só uma passada valeu; a outra parou pelo calor ({hot.Reason})";
            return runs[0];
        }
        static double? AvgD(IEnumerable<double?> v) => v.All(x => x is null) ? null : Math.Round(v.Average(x => x ?? 0), 1);
        static int? AvgI(IEnumerable<int?> v) => v.All(x => x is null) ? null : (int)Math.Round(v.Average(x => x ?? 0));
        var f = runs[0];
        var c = new BenchResult
        {
            Profile = f.Profile, Source = f.Source, Label = f.Label, Adapter = f.Adapter, Ok = true, Passes = runs.Count,
            Gt1Fps = Math.Round(runs.Average(r => r.Gt1Fps), 1), Gt2Fps = Math.Round(runs.Average(r => r.Gt2Fps), 1),
            LowFps = runs.Min(r => r.LowFps), CpuScore = (int)Math.Round(runs.Average(r => r.CpuScore)),
            GpuW = AvgD(runs.Select(r => r.GpuW)), CpuW = AvgD(runs.Select(r => r.CpuW)), CpuTestW = AvgD(runs.Select(r => r.CpuTestW)),
            GpuPowerUnknown = runs.Any(r => r.GpuPowerUnknown),
            GpuTemp = runs.Max(r => r.GpuTemp), CpuTemp = runs.Max(r => r.CpuTemp),
            GpuMhz = AvgI(runs.Select(r => r.GpuMhz)), GpuUtil = AvgI(runs.Select(r => r.GpuUtil)), Monitor = f.Monitor,
            StartGpuC = runs.Max(r => r.StartGpuC), StartCpuC = runs.Max(r => r.StartCpuC), GpuStopC = f.GpuStopC,
            LightW = AvgD(runs.Select(r => r.LightW)), LightOnTimePct = AvgD(runs.Select(r => r.LightOnTimePct)),
            ResponseMs = AvgD(runs.Select(r => r.ResponseMs)),
        };
        c.GraphicsScore = GraphicsPoints(c.Gt1Fps, c.Gt2Fps);
        c.Score = TotalPoints(c.GraphicsScore, c.CpuScore);
        double mean = runs.Average(r => r.Score);
        c.MarginPct = mean > 0 ? Math.Round(100 * (runs.Max(r => r.Score) - runs.Min(r => r.Score)) / mean, 1) : null;
        return c;
    }

    /// <summary>
    /// O mais rápido e o mais eficiente. Quando o segundo colocado fica dentro da margem de erro
    /// (a diferença entre a ida e a volta, no mínimo 2%), é empate técnico.
    /// </summary>
    public static (BenchResult? Fastest, BenchResult? Efficient, bool Tie) Best(List<BenchResult> results)
    {
        var ok = results.Where(r => r.Ok && r.Score > 0).OrderByDescending(r => r.Score).ToList();
        var fastest = ok.FirstOrDefault();
        bool tie = false;
        if (ok.Count > 1)
        {
            double margin = Math.Max(2.0, Math.Max(ok[0].MarginPct ?? 0, ok[1].MarginPct ?? 0));
            tie = 100.0 * (ok[0].Score - ok[1].Score) / ok[0].Score < margin;
        }
        return (fastest, ok.Where(r => r.PointsPerWatt is not null).OrderByDescending(r => r.PointsPerWatt).FirstOrDefault(), tie);
    }

    /// <summary>A medida de um perfil, para o cartão dele. null = não foi medido ou não terminou.</summary>
    public static BenchResult? For(IEnumerable<BenchResult> results, string profile, string source) =>
        results.FirstOrDefault(r => r.Ok && r.Score > 0 && r.Profile == profile && r.Source == source);

    public static string Summary(List<BenchResult> results)
    {
        var (fastest, efficient, tie) = Best(results);
        if (fastest is null)
            return results is [{ Profile: ProfileNames.Current } failed] ? $"A pontuação não terminou: {failed.Reason.TrimEnd('.')}."
                                                                         : "Nenhum perfil terminou a pontuação.";
        if (fastest.Profile == ProfileNames.Current) return $"{fastest.Label}: {fastest.Score} pontos, na placa {fastest.Adapter}.";
        string s = $"Maior pontuação: {fastest.Label} ({fastest.Score} pontos)";
        if (tie)
        {
            var second = results.Where(r => r.Ok && r != fastest).OrderByDescending(r => r.Score).First();
            s += $", em empate técnico com {second.Label} ({second.Score})";
        }
        s += ".";
        if (efficient is not null) s += $" Mais eficiente: {efficient.Label} ({efficient.PointsPerWatt:0.0} pontos gráficos por watt).";
        int bad = results.Count(r => !r.Ok);
        if (bad > 0) s += $" {bad} perfil(is) com problema: veja a tabela.";
        return s;
    }

    public static string StressSummary(Stress3DResult r)
    {
        if (r.HeatLost) return $"Interrompido: {r.Reason}.";
        if (r.Loops.Count == 0) return r.Ok ? "Nenhum loop terminou." : $"Não deu para rodar: {r.Reason}";
        string stab = r.StabilityPct is double s ? $"{s.ToString("0.0", CultureInfo.CurrentCulture)}%" : "?";
        if (r.Passed) return $"APROVADO: estabilidade de {stab} nos {r.Loops.Count} loops (mínimo {Stress3DResult.PassPct:0}%).";
        if (!r.Ok) return $"REPROVADO: {r.Reason}";
        if (r.Loops.Count < r.LoopsPlanned) return $"Interrompido no loop {r.Loops.Count} de {r.LoopsPlanned} (estabilidade até ali: {stab}).";
        return $"REPROVADO: estabilidade de {stab}, abaixo de {Stress3DResult.PassPct:0}%. O desempenho caiu com o calor: " +
               "veja nos loops quando o clock desceu.";
    }
}
