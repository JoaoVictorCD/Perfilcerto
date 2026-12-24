using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PerfilCerto.Hardware;

namespace PerfilCerto.Core;

/// <summary>Relatórios da pontuação 3D e do teste de estresse: gravar, ler o último e o texto.</summary>
public static class BenchReport
{
    public const int Format = 2;

    private static string Res() => $"{Render3D.DefaultWidth}x{Render3D.DefaultHeight}";

    /// <summary>Grava o relatório (relatorios/AAAA-MM-DD_HHMMSS, tipo "pontuacao_3d").</summary>
    public static string Save(string version, DateTime started, bool fast, List<BenchResult> results)
    {
        var best = BenchScore.Best(results);
        var data = Header("pontuacao_3d", version, started);
        data["rapido"] = fast;
        data["passadas"] = fast ? BenchTimes.Fast.Passes : BenchTimes.Full.Passes;
        data["resultado"] = results.All(r => r.Ok) ? "ok" : "avisos";
        data["mensagem"] = BenchScore.Summary(results);
        data["melhor_pontuacao"] = best.Fastest?.Label;
        data["empate_tecnico"] = best.Tie;
        data["melhor_eficiencia"] = best.Efficient?.Label;
        var goals = ProfileGoals.Evaluate(results);
        data["notas_objetivo"] = new JsonArray(goals.Select(g => (JsonNode)new JsonObject
        {
            ["perfil"] = g.Result.Label, ["objetivo"] = g.Goal, ["nota"] = g.Grade, ["minimo_ok"] = g.Gate, ["minimo"] = g.GateText,
            ["veredito"] = g.Verdict,
            ["criterios"] = new JsonArray(g.Criteria.Select(c => (JsonNode)new JsonObject
            {
                ["nome"] = c.Name, ["peso"] = c.Weight, ["valor"] = Math.Round(c.Value, 3), ["medido"] = c.Detail,
            }).ToArray()),
        }).ToArray());
        data["resultados"] = JsonSerializer.SerializeToNode(results);
        return Write(data, started, Text(version, started, fast, results));
    }

    private static JsonObject Header(string type, string version, DateTime started) => new()
    {
        ["id"] = Reports.Id(started), ["tipo"] = type, ["formato"] = Format,
        ["versao"] = version,
        ["inicio"] = Reports.Stamp(started),
        ["fim"] = Reports.Stamp(DateTime.Now),
        ["resolucao"] = Res(),
    };

    private static string Write(JsonObject data, DateTime started, string text)
    {
        string folder = Reports.CreateFolder(started);
        Reports.Write(folder, data, text);
        return folder;
    }

    public static string Text(string version, DateTime started, bool fast, List<BenchResult> results)
    {
        var inv = CultureInfo.InvariantCulture;
        var t = fast ? BenchTimes.Fast : BenchTimes.Full;
        var sb = new StringBuilder();
        sb.AppendLine($"Pontuação 3D do PerfilCerto {version} - {started:yyyy-MM-dd HH:mm}");
        sb.AppendLine($"Cena própria em Direct3D 11, {Res()}, fora da tela, até 3 quadros na fila. Por perfil: tarefa leve de " +
                      $"{t.Light:0} s (60 FPS travados a 1280x720 na placa integrada + uma conta curta da CPU a cada 0,5 s), aquecimento de " +
                      $"{t.Warmup:0} s (não conta), teste gráfico 1 (geometria) e 2 (sombreamento) de {t.Graphics:0} s cada " +
                      $"(o 1º segundo não conta) e teste de CPU de {t.Cpu:0} s. Antes de cada medição: {t.Settle:0} s para o perfil " +
                      $"assentar e espera até GPU {Benchmark3D.CoolGpuC} °C e CPU {Benchmark3D.CoolCpuC} °C (no máximo {t.CoolMax:0} s).");
        sb.AppendLine(t.Passes > 1
            ? "Duas passadas, a segunda na ordem inversa; a margem é a diferença entre elas."
            : "Uma passada (rápida): sem margem de erro medida; diferenças abaixo de 2% são empate.");
        sb.AppendLine("Pontos: gráficos = 40 x média harmônica do FPS dos dois testes; CPU = milhões de contas por segundo; " +
                      "final = média harmônica ponderada (85% gráficos, 15% CPU). Não comparável com o 3DMark.");
        sb.AppendLine(BenchScore.Summary(results));
        sb.AppendLine();
        sb.AppendLine("  perfil                    pontos  gráf.   CPU   GT1 FPS  GT2 FPS  1% lentos  CPU+GPU  pts/W  GPU MHz  uso   GPU °C  início GPU/CPU  margem  resultado");
        foreach (var r in results)
        {
            string w = r.TotalW is double tw ? $"{tw.ToString("0.0", inv)} W" : "?";
            sb.AppendLine($"  {r.Label,-25} {r.Score,6} {r.GraphicsScore,6} {r.CpuScore,6} {r.Gt1Fps.ToString("0.0", inv),8} " +
                          $"{r.Gt2Fps.ToString("0.0", inv),8} {r.LowFps.ToString("0.0", inv),10} {w,8} " +
                          $"{(r.PointsPerWatt?.ToString("0.0", inv) ?? "-"),6} {(r.GpuMhz?.ToString() ?? "-"),8} " +
                          $"{(r.GpuUtil is int u ? u + "%" : "-"),5} {(r.GpuTemp?.ToString() ?? "-"),7} " +
                          $"{$"{r.StartGpuC?.ToString() ?? "-"}/{r.StartCpuC?.ToString() ?? "-"} °C",15} " +
                          $"{(r.MarginPct is double m ? m.ToString("0.0", inv) + "%" : "-"),7}  " +
                          $"{(r.Ok ? "ok" + (r.Reason.Length > 0 ? " (" + r.Reason + ")" : "") : "FALHOU: " + r.Reason)}");
        }
        sb.AppendLine();
        foreach (var r in results.Where(r => r.Adapter.Length > 0).GroupBy(r => r.Adapter))
            sb.AppendLine($"  Placa {r.Key}: {string.Join(", ", r.Select(x => x.Label))}");

        var goals = ProfileGoals.Evaluate(results);
        if (goals.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Notas por objetivo (0 a 100). Cada perfil é julgado pelo que promete; cada critério compara com o melhor");
            sb.AppendLine("valor da rodada (o melhor vale 100%). Sem o mínimo do objetivo, o perfil não atinge o objetivo.");
            sb.AppendLine("  Economia: mínimo = 60 FPS na tarefa leve (95% dos quadros no tempo) e resposta da CPU em até 33 ms (2 quadros a 60 Hz);");
            sb.AppendLine("            consumo na tarefa leve 60%, consumo em carga 20%, tempo de resposta 20%.");
            sb.AppendLine("  Equilibrado: mínimo = 85% da maior pontuação; eficiência 45%, pontuação 35%, consumo na tarefa leve 10%,");
            sb.AppendLine("            temperatura da placa 10%.");
            sb.AppendLine("  Desempenho: mínimo = nenhuma passada parada pelo calor; pontuação 65%, 1% mais lentos 20%, folga de temperatura 15%.");
            sb.AppendLine("  Nota: 85 ou mais = atingiu; 65 a 84 = parcial; abaixo de 65 = abaixo.");
            sb.AppendLine(ProfileGoals.Summary(goals));
            foreach (var g in goals)
            {
                sb.AppendLine($"  {g.Result.Label,-25} nota {g.Grade,3}  {g.Verdict,-11} mínimo: {g.GateText}");
                foreach (var c in g.Criteria)
                    sb.AppendLine($"      {c.Name,-30} peso {c.Weight * 100,3:0}%  {c.Value * 100,5:0}%  ({c.Detail})");
            }
        }
        return sb.ToString();
    }

    /// <summary>A pontuação mais recente (do formato atual), para mostrar ao abrir a aba.</summary>
    public static (string Folder, string When, bool Fast, List<BenchResult> Results)? LoadLast() =>
        FirstReadable(Reports.NewestFirst(t => t == "pontuacao_3d"));

    /// <summary>A primeira pontuação que dá para ler: um relatório estragado não esconde os anteriores.</summary>
    public static (string Folder, string When, bool Fast, List<BenchResult> Results)? FirstReadable(
        IEnumerable<(string Folder, JsonObject Data)> reports)
    {
        foreach (var (dir, d) in reports)
        {
            try
            {
                if ((int?)d["formato"] != Format || d["resultados"] is not JsonArray arr) continue;
                var list = arr.OfType<JsonObject>().Select(o => o.Deserialize<BenchResult>()!).ToList();
                return (dir, When(d), (bool?)d["rapido"] ?? true, list);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
            {
                Log.Error($"Pontuação: relatório ilegível em {dir}; usando o anterior", ex);
            }
        }
        return null;
    }

    private static string When(JsonObject d) => Reports.When((string?)d["inicio"]);

    // -- teste de estresse ---------------------------------------------------------

    public static string SaveStress(string version, DateTime started, Stress3DResult r)
    {
        var data = Header("estresse_3d", version, started);
        data["perfil"] = r.Label;
        data["placa"] = r.Adapter;
        data["loops_planejados"] = r.LoopsPlanned;
        data["estabilidade_pct"] = r.StabilityPct;
        data["aprovado"] = r.Passed;
        data["falha"] = r.Ok ? "" : r.Reason;
        data["resultado"] = r.Passed ? "ok" : "falha";
        data["mensagem"] = BenchScore.StressSummary(r);
        data["loops"] = JsonSerializer.SerializeToNode(r.Loops);
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine($"Teste de estresse 3D do PerfilCerto {version} - {started:yyyy-MM-dd HH:mm}");
        sb.AppendLine($"Perfil {r.Label}, placa {r.Adapter}, {Res()}. {r.LoopsPlanned} loops de {Benchmark3D.StressLoopSeconds:0} s " +
                      "(metade geometria, metade sombreamento), sem aquecimento.");
        sb.AppendLine("Estabilidade = pontos do pior loop / do melhor loop. Passa com 97% ou mais, todos os loops e nenhum artefato.");
        sb.AppendLine(BenchScore.StressSummary(r));
        sb.AppendLine();
        sb.AppendLine("  loop  pontos  GT1 FPS  GT2 FPS  GPU MHz  GPU W  GPU °C");
        foreach (var l in r.Loops)
            sb.AppendLine($"  {l.Number,4} {l.Score,7} {l.Gt1Fps.ToString("0.0", inv),8} {l.Gt2Fps.ToString("0.0", inv),8} " +
                          $"{l.GpuMhz,8} {l.GpuW.ToString("0.0", inv),6} {l.GpuTemp,7}");
        return Write(data, started, sb.ToString());
    }

    /// <summary>O teste de estresse mais recente.</summary>
    public static (string Folder, string When, Stress3DResult Result)? LoadLastStress()
    {
        foreach (var (dir, d) in Reports.NewestFirst(t => t == "estresse_3d"))
        {
            if (d["loops"] is not JsonArray arr) continue;
            try
            {
                var r = new Stress3DResult
                {
                    Label = (string?)d["perfil"] ?? "", Adapter = (string?)d["placa"] ?? "",
                    LoopsPlanned = (int?)d["loops_planejados"] ?? Benchmark3D.StressLoops, Reason = (string?)d["falha"] ?? "",
                };
                r.Ok = r.Reason.Length == 0;
                r.Loops.AddRange(arr.OfType<JsonObject>().Select(o => o.Deserialize<StressLoop>()!));
                return (dir, When(d), r);
            }
            catch (JsonException) { }
        }
        return null;
    }
}
