using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using PerfilCerto.Hardware;

namespace PerfilCerto.Core;

/// <summary>Resultado de um perfil na pontuação 3D.</summary>
public sealed class BenchResult
{
    [JsonPropertyName("perfil")] public string Profile { get; set; } = "";
    [JsonPropertyName("fonte")] public string Source { get; set; } = "";
    [JsonPropertyName("rotulo")] public string Label { get; set; } = "";
    [JsonPropertyName("placa")] public string Adapter { get; set; } = "";
    [JsonPropertyName("fps")] public double Fps { get; set; }
    [JsonPropertyName("fps_1pct")] public double LowFps { get; set; }
    [JsonPropertyName("gpu_w")] public double? GpuW { get; set; }
    [JsonPropertyName("cpu_w")] public double? CpuW { get; set; }
    [JsonPropertyName("gpu_temp")] public int? GpuTemp { get; set; }
    [JsonPropertyName("cpu_temp")] public int? CpuTemp { get; set; }
    [JsonPropertyName("ok")] public bool Ok { get; set; }
    [JsonPropertyName("motivo")] public string Reason { get; set; } = "";

    /// <summary>CPU + placa de vídeo (na placa integrada, o consumo dela já está no da CPU).</summary>
    [JsonIgnore] public double? TotalW => CpuW is null && GpuW is null ? null : (CpuW ?? 0) + (GpuW ?? 0);
    [JsonIgnore] public double? FpsPerWatt => TotalW is double w && w > 0 ? Math.Round(Fps / w, 2) : null;
}

/// <summary>
/// Pontuação 3D: mede o teste 3D com o perfil que estiver aplicado. Quem troca os perfis é o
/// aplicativo (App.RunBenchmark), um de cada vez; aqui fica a medição e o relatório.
/// </summary>
public static class Benchmark3D
{
    /// <summary>Mede o perfil atual por alguns segundos. Com a placa dedicada desligada (Eco), mede a integrada.</summary>
    public static BenchResult Measure(AsusAcpi? asus, GpuHolder gpu, double seconds, Func<bool> stop, Action<byte[]>? preview)
    {
        var result = new BenchResult();
        using var noEco = PowerThrottling.Off();
        var r3d = Render3D.TryOpen(out string error);
        if (r3d is null)
        {
            result.Reason = error;
            return result;
        }
        try
        {
            var nvml = r3d.IsNvidia ? gpu.Get() : null;
            r3d.MakeReference();                 // no clock deste perfil: quadros iguais entre si = estável
            using var cpu = new CpuSampler(asus);
            int stopTemp = Limits.EffectiveGpuTempStop(nvml?.SlowdownTemperature());
            var r = r3d.Run(seconds, () => nvml is null ? (0, 0, 0) : (nvml.Temperature() ?? 0, nvml.PowerW() ?? 0, nvml.ClockMhz() ?? 0),
                            stopTemp, stop, preview);
            cpu.Stop();
            result.Adapter = r3d.AdapterName;
            result.Fps = r.AvgFps;
            result.LowFps = r.LowFps;
            result.GpuW = nvml is null ? null : r.AvgGpuW;
            result.GpuTemp = nvml is null ? null : r.MaxGpuTemp;
            result.CpuW = cpu.AvgWatts;
            result.CpuTemp = cpu.MaxTemp;
            result.Ok = r.Ok;
            result.Reason = r.Ok ? "" : r.Detail;
            return result;
        }
        catch (Exception ex) when (ex is InvalidOperationException or SharpGen.Runtime.SharpGenException)
        {
            result.Reason = ex.Message;
            return result;
        }
        finally
        {
            r3d.Dispose();
        }
    }

    /// <summary>Grava o relatório (relatorios/AAAA-MM-DD_HHMMSS, tipo "pontuacao_3d").</summary>
    public static string Save(string version, DateTime started, bool fast, List<BenchResult> results)
    {
        string id = started.ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture);
        string folder = Path.Combine(Paths.DataDir, "relatorios", id);
        Directory.CreateDirectory(folder);
        var best = Best(results);
        var data = new JsonObject
        {
            ["id"] = id, ["tipo"] = "pontuacao_3d", ["versao"] = version,
            ["inicio"] = started.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
            ["fim"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
            ["rapido"] = fast, ["resolucao"] = $"{Render3D.Width}x{Render3D.Height}",
            ["resultado"] = results.All(r => r.Ok) ? "ok" : "avisos",
            ["mensagem"] = Summary(results),
            ["melhor_fps"] = best.Fastest?.Label, ["melhor_eficiencia"] = best.Efficient?.Label,
            ["resultados"] = JsonSerializer.SerializeToNode(results),
        };
        Files.WriteAtomic(Path.Combine(folder, "relatorio.json"), data.ToJsonString(Config.JsonOptions));
        File.WriteAllText(Path.Combine(folder, "relatorio.txt"), Text(version, started, results), Encoding.UTF8);
        return folder;
    }

    public static (BenchResult? Fastest, BenchResult? Efficient) Best(List<BenchResult> results)
    {
        var ok = results.Where(r => r.Ok && r.Fps > 0).ToList();
        return (ok.OrderByDescending(r => r.Fps).FirstOrDefault(),
                ok.Where(r => r.FpsPerWatt is not null).OrderByDescending(r => r.FpsPerWatt).FirstOrDefault());
    }

    public static string Summary(List<BenchResult> results)
    {
        var (fastest, efficient) = Best(results);
        if (fastest is null) return "Nenhum perfil terminou o teste 3D.";
        string s = $"Mais rápido: {fastest.Label} ({fastest.Fps:0} FPS).";
        if (efficient is not null) s += $" Mais eficiente: {efficient.Label} ({efficient.FpsPerWatt:0.00} FPS por watt).";
        int bad = results.Count(r => !r.Ok);
        if (bad > 0) s += $" {bad} perfil(is) com problema: veja a tabela.";
        return s;
    }

    public static string Text(string version, DateTime started, List<BenchResult> results)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine($"Pontuação 3D do PerfilCerto {version} - {started:yyyy-MM-dd HH:mm}");
        sb.AppendLine($"Cena própria em Direct3D 11, {Render3D.Width}x{Render3D.Height}, desenhada fora da tela.");
        sb.AppendLine(Summary(results));
        sb.AppendLine();
        sb.AppendLine("  perfil                       placa                      FPS   1% lentos   CPU+GPU    FPS/W   GPU °C   resultado");
        foreach (var r in results)
        {
            string w = r.TotalW is double t ? $"{t.ToString("0.0", inv)} W" : "?";
            string eff = r.FpsPerWatt is double e ? e.ToString("0.00", inv) : "-";
            string adapter = r.Adapter.Length > 26 ? r.Adapter[..26] : r.Adapter;
            sb.AppendLine($"  {r.Label,-28} {adapter,-26} {r.Fps.ToString("0.0", inv),6} {r.LowFps.ToString("0.0", inv),10} {w,10} {eff,8} " +
                          $"{(r.GpuTemp?.ToString() ?? "-"),7}   {(r.Ok ? "ok" : "FALHOU: " + r.Reason)}");
        }
        return sb.ToString();
    }

    /// <summary>A pontuação mais recente, para mostrar ao abrir a aba.</summary>
    public static (string Folder, string When, List<BenchResult> Results)? LoadLast()
    {
        foreach (var (dir, d) in Files.ReportsNewestFirst())
        {
            if ((string?)d["tipo"] != "pontuacao_3d" || d["resultados"] is not JsonArray arr) continue;
            try
            {
                var list = arr.OfType<JsonObject>().Select(o => o.Deserialize<BenchResult>()!).ToList();
                string when = DateTime.TryParse((string?)d["inicio"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
                    ? t.ToString("dd/MM/yyyy HH:mm") : "";
                return (dir, when, list);
            }
            catch (JsonException) { }
        }
        return null;
    }
}
