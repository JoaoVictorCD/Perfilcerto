using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using PerfilCerto.Hardware;

namespace PerfilCerto.Core;

/// <summary>
/// Curva da CPU (port de cpu_sweep.py): qual modo da ASUS o perfil Equilibrado usa.
/// Mede a CPU em todos os núcleos nos modos Equilibrado, Silencioso e Equilibrado de novo,
/// esfriando até 60 °C antes de cada medição. As duas medições do Equilibrado precisam
/// bater (até 7%). O Silencioso vence com pelo menos 80% do desempenho e 5% mais
/// eficiência, se a placa de vídeo não cair abaixo de 90% nele.
/// </summary>
public static class CpuCurve
{
    public const int CoolC = 60;
    public const int HotC = 95;
    public const double MaxDrift = 0.07;
    public const double MinPerf = 0.80;
    public const double MinGain = 1.05;
    public const double MinGpu = 0.90;
    public const double Seconds = 25;

    public sealed class Outcome
    {
        public JsonObject Report { get; } = new()
        {
            ["pontos"] = new JsonArray(), ["tipo"] = "modo", ["perfil"] = new JsonObject(), ["suportado"] = false,
            ["motivo"] = "", ["gpu"] = null,
        };
        /// <summary>Modo da ASUS para o Equilibrado: Silencioso (2) se venceu, Equilibrado (0) se perdeu,
        /// null se a medição não valeu (o perfil fica como está).</summary>
        public int? AsusMode { get; set; }
        public string Message
        {
            get => (string?)Report["motivo"] ?? "";
            set => Report["motivo"] = value;
        }
    }

    public static Outcome Sweep(ICpuBackend b, bool fast, Action<string> log, Action<CpuCurvePoint>? onPoint,
                                Func<bool> stop, Func<int, double?>? gpuCheck = null)
    {
        var o = new Outcome();
        double seconds = fast ? 12 : Seconds;
        if (!b.HasModes)
        {
            o.Message = "Sem os modos da ASUS: o Equilibrado fica com o ajuste padrão da CPU.";
            log("  " + o.Message);
            return o;
        }
        if (!b.CanMeasure)
        {
            o.Message = "Este PC não informa o consumo da CPU: o Equilibrado fica como está.";
            log("  " + o.Message);
            return o;
        }
        log($"Curva da CPU: modo Equilibrado x Silencioso da ASUS ({seconds:0} s por medição)...");
        var plan = new (int Mode, string Label)[]
        {
            (AsusModes.Balanced, "Equilibrado"), (AsusModes.Silent, "Silencioso"), (AsusModes.Balanced, "Equilibrado (de novo)"),
        };
        var points = new List<CpuCurvePoint>();
        try
        {
            foreach (var (mode, label) in plan)
            {
                if (stop()) return o;
                b.SetMode(mode);
                int? t = b.CoolDown(fast ? 45 : 150, stop);
                b.Measure(fast ? 5 : 8);                       // aquecimento (não conta)
                if (stop()) return o;
                var p = b.Measure(seconds);
                p.Mode = mode;
                p.Label = label;
                p.StartTemp = t;
                points.Add(p);
                onPoint?.Invoke(p);
                log($"  {label,-22}: {p.Rate:0.00} M it/s, {(p.Watts?.ToString("0.0") ?? "?")} W, " +
                    $"{(p.Temp?.ToString() ?? "?")} °C (começou a {(t?.ToString() ?? "?")} °C)" +
                    (p.Balance is double bal ? $", núcleos {100 * bal:0}% iguais" : ""));
            }
        }
        finally
        {
            b.SetMode(AsusModes.Balanced);
        }
        var b1 = points[0];
        var s = points[1];
        var b2 = points[2];
        if (b1.Watts is not double w1 || s.Watts is not double ws || b2.Watts is not double w2)
        {
            o.Message = "Não foi possível medir o consumo da CPU: o Equilibrado fica como está.";
            log("  " + o.Message);
            o.Report["pontos"] = JsonSerializer.SerializeToNode(points);
            return o;
        }
        double drift = Math.Max(Math.Abs(b1.Rate - b2.Rate) / Math.Max(b1.Rate, b2.Rate), Math.Abs(w1 - w2) / Math.Max(w1, w2));
        o.Report["deriva_pct"] = Math.Round(100 * drift, 1);
        double refRate = (b1.Rate + b2.Rate) / 2, refW = (w1 + w2) / 2;
        foreach (var p in points)
        {
            p.PerfPct = Math.Round(100 * p.Rate / refRate, 1);
            p.PowerPct = Math.Round(100 * p.Watts!.Value / refW, 1);
            p.Eff = Math.Round(p.Rate / p.Watts!.Value, 4);
        }
        o.Report["suportado"] = true;
        try
        {
            if (drift > MaxDrift)
            {
                b1.Valid = b2.Valid = false;
                o.Message = $"As duas medições do modo Equilibrado diferiram {100 * drift:0}% (o notebook mudou de temperatura " +
                            "no meio): a medição não vale e o Equilibrado fica como está.";
                log("  " + o.Message);
                return o;
            }
            double gain = s.Rate / ws / (refRate / refW);
            double perf = s.Rate / refRate;
            string hot = (b1.Temp ?? 0) < HotC ? "" : " (no modo Equilibrado a CPU bate no limite térmico)";
            if (perf < MinPerf || gain < MinGain)
            {
                string why = perf < MinPerf ? $"abaixo do mínimo de {100 * MinPerf:0}%" : $"ganho de eficiência abaixo de {100 * (MinGain - 1):0}%";
                o.Message = $"O Silencioso entregou {100 * perf:0.0}% do desempenho e {100 * (gain - 1):+0;-0}% de eficiência " +
                            $"({why}): o Equilibrado fica no modo Equilibrado da ASUS.";
                o.AsusMode = AsusModes.Balanced;
                log("  " + o.Message);
                return o;
            }
            if (gpuCheck is not null && !stop())
            {
                log("  Conferindo a placa de vídeo nos dois modos...");
                double? gBal = gpuCheck(AsusModes.Balanced), gSil = gpuCheck(AsusModes.Silent);
                if (!stop() && (gBal is null || gSil is null))
                {
                    o.Message = "A placa de vídeo não terminou o teste nos dois modos (calor ou falha; veja o registro): " +
                                "o Equilibrado fica no modo Equilibrado da ASUS.";
                    o.AsusMode = AsusModes.Balanced;
                    log("  " + o.Message);
                    return o;
                }
                if (gBal is double gb && gSil is double gs && gb > 0)
                {
                    o.Report["gpu"] = new JsonObject
                    {
                        ["equilibrado"] = gb, ["silencioso"] = gs, ["pct"] = Math.Round(100 * gs / gb, 1),
                    };
                    log($"  GPU no Silencioso: {100 * gs / gb:0}% do desempenho no Equilibrado.");
                    if (gs < MinGpu * gb)
                    {
                        o.Message = $"O Silencioso economiza na CPU, mas a placa de vídeo cai para {100 * gs / gb:0}%: " +
                                    "o Equilibrado fica no modo Equilibrado da ASUS.";
                        o.AsusMode = AsusModes.Balanced;
                        log("  " + o.Message);
                        return o;
                    }
                }
            }
            o.AsusMode = AsusModes.Silent;
            o.Report["perfil"] = new JsonObject { ["asus_mode"] = AsusModes.Silent };
            o.Message = $"Equilibrado no modo Silencioso da ASUS (turbo ligado): {100 * perf:0}% do desempenho da CPU " +
                        $"com {s.PowerPct:0}% do consumo{hot}.";
            log("  " + o.Message);
            return o;
        }
        finally
        {
            o.Report["pontos"] = JsonSerializer.SerializeToNode(points);
        }
    }

    /// <summary>Carga em todos os núcleos com o perfil Desempenho ativo (validação, como o validate_cpu da Python).</summary>
    public static JsonObject Validate(AsusAcpi? asus, Profile performance, bool fast, Action<string> log, Func<bool> stop)
    {
        int seconds = fast ? 60 : 120;
        log($"Validando a CPU no perfil Desempenho por {seconds} s...");
        PowerPlans.Activate(performance.SchemeGuid);
        if (asus is not null && performance.AsusMode is int mode)
            try { asus.SetMode(mode); } catch (Exception) { }
        int? before = asus?.CpuTemp();
        using var sampler = new CpuSampler(asus, skipMs: 5000);
        var r = CpuLoad.Run(seconds, stop: stop);
        sampler.Stop();
        int? after = sampler.MaxTemp ?? asus?.CpuTemp();
        double? power = sampler.AvgWatts;
        log($"  {r.Workers} núcleos lógicos, {(r.Ok ? "sem erros" : "COM ERROS")}; temperatura {(after?.ToString() ?? "indisponível")} °C; " +
            $"consumo {(power?.ToString("0.0") ?? "não disponível")} W");
        if (after >= HotC) log("  A CPU ficou muito quente. Limpe as ventoinhas e use o perfil Equilibrado.");
        return new JsonObject
        {
            ["ok"] = r.Ok, ["nucleos"] = r.Workers, ["temp_antes"] = before, ["temp_depois"] = after,
            ["temp_confiavel"] = asus is not null, ["potencia_w"] = power,
        };
    }
}
