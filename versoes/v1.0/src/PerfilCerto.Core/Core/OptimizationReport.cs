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

/// <summary>Relatório da otimização em relatorios/AAAA-MM-DD_HHMMSS, gravado a cada passo
/// (o mesmo formato da versão Python, que também o lista).</summary>
public sealed class OptimizationReport
{
    private readonly DateTime _started = DateTime.Now;
    public string Folder { get; }
    public JsonObject Data { get; }

    public OptimizationReport(string version, string kind = "otimizacao")
    {
        Folder = Reports.CreateFolder(_started);
        Data = new JsonObject
        {
            ["id"] = Reports.Id(_started), ["tipo"] = kind, ["versao"] = version,
            ["inicio"] = Reports.Stamp(_started),
            ["resultado"] = "em-andamento", ["passos"] = new JsonArray(),
        };
        Save();
    }

    public void Log(string message)
    {
        try { File.AppendAllText(Path.Combine(Folder, Reports.LogName), $"[{DateTime.Now:HH:mm:ss}] {message}\n", Encoding.UTF8); }
        catch (IOException) { }
    }

    public void Save()
    {
        Data["duracao_min"] = Math.Round((DateTime.Now - _started).TotalMinutes, 1);
        try
        {
            Reports.Write(Folder, Data, Text(Data));
        }
        catch (IOException) { }
    }

    public void Finish(Dictionary<string, Profile>? profiles)
    {
        Data["fim"] = Reports.Stamp(DateTime.Now);
        if (profiles is not null) Data["perfis"] = JsonSerializer.SerializeToNode(profiles);
        Save();
    }

    /// <summary>O relatório em texto (a parte da GPU do report_text da versão Python).</summary>
    public static string Text(JsonObject d)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine($"Relatório do PerfilCerto {d["versao"]} - {d["inicio"]}");
        sb.AppendLine($"Duração: {d["duracao_min"]} min");
        sb.AppendLine($"GPU: {d["gpu"] ?? "?"} (driver {d["driver"] ?? "?"})");
        sb.AppendLine($"Resultado: {d["resultado"]}");
        if ((string?)d["mensagem"] is string m && m != "") sb.AppendLine(m);
        if (d["limite_nucleo"] is not null)
        {
            sb.AppendLine($"Maior offset aprovado: núcleo +{d["limite_nucleo"]} MHz, memória +{d["limite_memoria"]} MHz");
            sb.AppendLine($"Usado (com margem): núcleo +{d["final_nucleo"] ?? 0} MHz, memória +{d["final_memoria"] ?? 0} MHz");
        }
        if (d["confirmacao_3d"] is JsonArray c3 && c3.Count > 0)
        {
            sb.AppendLine().AppendLine("Confirmação 3D (Direct3D 11):");
            foreach (var c in c3.OfType<JsonObject>())
                sb.AppendLine($"  núcleo +{c["core"]}, memória +{c["mem"]}: " +
                              (c["fps"] is not null ? $"{c["fps"]} FPS" : $"sombreamento {c["fps_gt2"]} FPS, geometria {c["fps_gt1"] ?? "-"} FPS") +
                              $" (1% mais lentos {c["fps_1pct"]}), " +
                              $"{c["temp"]} °C, {c["conferencias"]} conferências: " +
                              ((bool?)c["ok"] == true ? "aprovado" : $"FALHOU ({c["motivo"]})"));
        }
        if (d["eficiencia"]?["pontos"] is JsonArray pts && pts.Count > 0)
        {
            sb.AppendLine().AppendLine("Varredura de eficiência da GPU:");
            sb.AppendLine("  limite      clock    desempenho   consumo   desempenho/W   resultado");
            var list = pts.OfType<JsonObject>().Select(p => p.Deserialize<SweepPoint>()!).ToList();
            var reference = list.FirstOrDefault(p => p.Frac == 1.0 && p.Ok && p.Rate > 0);
            foreach (var p in list)
            {
                string cap = p.Cap > 0 ? $"{p.Cap} MHz" : "sem limite";
                if (p.Ok)
                {
                    string perf = reference is null ? "     - " : (100 * p.Rate / reference.Rate).ToString("0.0", inv).PadLeft(6) + " %";
                    string eff = p.Watts > 0 ? (p.Rate / p.Watts).ToString("0.000", inv).PadLeft(8) : "       -";
                    sb.AppendLine($"  {cap,-11} {p.Clock,5} MHz  {perf}   {p.Watts.ToString("0.0", inv),5} W   {eff}       ok");
                }
                else
                    sb.AppendLine($"  {cap,-11} {p.Clock,5} MHz        -          -          -          FALHOU ({p.Reason})");
            }
            if ((string?)d["eficiencia"]?["motivo"] is string why) sb.AppendLine($"  {why}");
        }
        if (d["eficiencia_cpu"]?["pontos"] is JsonArray cps && cps.Count > 0)
        {
            sb.AppendLine().AppendLine("Curva da CPU (modo da ASUS do Equilibrado):");
            sb.AppendLine("  modo                    desempenho     consumo    temp.   início   desempenho/W");
            foreach (var p in cps.OfType<JsonObject>().Select(n => n.Deserialize<CpuCurvePoint>()!))
            {
                string perf = p.PerfPct is double pp ? $"{pp.ToString("0.0", inv),6} %" : $"{p.Rate.ToString("0.00", inv),6}";
                string watts = p.Watts is double w ? $"{w.ToString("0.0", inv),5} W" : "    ? W";
                string eff = p.Eff is double e ? e.ToString("0.000", inv) : "-";
                sb.AppendLine($"  {p.Label,-22}  {perf}     {watts}   {p.Temp?.ToString() ?? "?",3} °C  {p.StartTemp?.ToString() ?? "?",3} °C   {eff}" +
                              (p.Valid ? "" : "  (não vale)"));
            }
        }
        if ((string?)d["eficiencia_cpu"]?["motivo"] is string cpuWhy && cpuWhy != "") sb.AppendLine($"  {cpuWhy}");
        if (d["cpu"] is JsonObject cpuVal)
            sb.AppendLine($"Validação da CPU (Desempenho): {((bool?)cpuVal["ok"] == true ? "sem erros" : "COM ERROS")}, " +
                          $"{cpuVal["nucleos"]} núcleos, até {cpuVal["temp_depois"]?.ToString() ?? "?"} °C, " +
                          $"{cpuVal["potencia_w"]?.ToString() ?? "?"} W");
        if (d["perfis"] is JsonObject profs)
        {
            sb.AppendLine().AppendLine("Perfis:");
            foreach (var (key, node) in profs)
            {
                if (node?.Deserialize<Profile>() is not Profile p) continue;
                string cap = p.GpuClockCapMhz > 0 ? $"clock máx. {p.GpuClockCapMhz} MHz" : "sem limite de clock";
                string cpu = (p.CpuFreqCapMhz > 0 ? $", CPU máx. {p.CpuFreqCapMhz} MHz" : "") +
                             (p.AsusMode is int mode ? $", modo {AsusModes.Display(mode)} da ASUS" : "");
                sb.AppendLine($"  {ProfileNames.Display(key)}: turbo modo {p.BoostMode}, EPP {p.Epp}, " +
                              $"GPU núcleo +{p.CoreOffset}, memória +{p.MemOffset}, {cap}{cpu}");
            }
        }
        sb.AppendLine().AppendLine("Passos testados:");
        if (d["passos"] is JsonArray steps)
            foreach (var s in steps.OfType<JsonObject>().Select(n => n.Deserialize<TuneStep>()!))
            {
                string status = s.Ok ? "ok" : $"FALHOU ({s.Reason})";
                string band = s.BandwidthGbps is double b ? $"{b.ToString("0", inv)} GB/s" : "-";
                sb.AppendLine($"  {s.Phase,-9} núcleo +{s.Core,-4} memória +{s.Mem,-4} {s.MaxGpuTemp,3} °C  {band,9}  {status}");
            }
        return sb.ToString();
    }
}
