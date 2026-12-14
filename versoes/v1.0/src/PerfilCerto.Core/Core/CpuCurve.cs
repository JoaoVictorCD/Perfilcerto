using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;
using PerfilCerto.Hardware;

namespace PerfilCerto.Core;

/// <summary>Carga em todos os núcleos com uma conta de resultado conhecido (como o cpu_stress.py).</summary>
public static class CpuLoad
{
    public sealed record Result(bool Ok, long RoundsOk, long RoundsBad, int Workers, int Rounds, double Seconds,
                                long MinThread = 0, long MaxThread = 0)
    {
        /// <summary>Trabalho do núcleo mais lento / do mais rápido. Bem abaixo de 1 = o Windows segurou parte das threads.</summary>
        public double Balance => MaxThread > 0 ? (double)MinThread / MaxThread : 1;

        /// <summary>Milhões de iterações por segundo, todos os núcleos juntos (o desempenho).</summary>
        public double Mips => Seconds > 0 ? RoundsOk * (double)Rounds / Seconds / 1e6 : 0;
    }

    public static Result Run(double seconds, int rounds = 100_000, int? workers = null, Func<bool>? stop = null)
    {
        int n = workers ?? Environment.ProcessorCount;
        long ok = 0, bad = 0;
        var perThread = new long[n];
        var sw = Stopwatch.StartNew();
        var threads = Enumerable.Range(0, n).Select(i => new Thread(() =>
        {
            PowerThrottling.OffForCurrentThread();
            ulong seed = 1000 + (ulong)i;
            ulong expected = Diagnostics.Work(seed, rounds);
            long myOk = 0, myBad = 0;
            while (sw.Elapsed.TotalSeconds < seconds && stop?.Invoke() != true)
            {
                if (Diagnostics.Work(seed, rounds) == expected) myOk++;
                else myBad++;
            }
            Interlocked.Add(ref ok, myOk);
            Interlocked.Add(ref bad, myBad);
            perThread[i] = myOk + myBad;
        }) { IsBackground = true, Name = $"cpu-{i}" }).ToList();
        using var noEco = PowerThrottling.Off();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        return new Result(bad == 0, ok, bad, n, rounds, sw.Elapsed.TotalSeconds, perThread.Min(), perThread.Max());
    }
}

/// <summary>Uma medição da CPU (nomes da versão Python).</summary>
public sealed class CpuCurvePoint
{
    [JsonPropertyName("medida")] public string Kind { get; set; } = "modo";
    [JsonPropertyName("limite")] public int Mode { get; set; }
    [JsonPropertyName("rotulo")] public string Label { get; set; } = "";
    [JsonPropertyName("rate")] public double Rate { get; set; }
    [JsonPropertyName("watts")] public double? Watts { get; set; }
    [JsonPropertyName("temp")] public int? Temp { get; set; }
    [JsonPropertyName("mhz")] public int? Mhz { get; set; }
    [JsonPropertyName("temp_inicio")] public int? StartTemp { get; set; }
    [JsonPropertyName("valido")] public bool Valid { get; set; } = true;
    [JsonPropertyName("perf_pct")] public double? PerfPct { get; set; }
    [JsonPropertyName("consumo_pct")] public double? PowerPct { get; set; }
    [JsonPropertyName("eff")] public double? Eff { get; set; }
    /// <summary>Trabalho do núcleo mais lento / do mais rápido (1 = carga igual em todos).</summary>
    [JsonPropertyName("equilibrio_nucleos")] public double? Balance { get; set; }
}

public interface ICpuBackend
{
    bool HasModes { get; }
    bool CanMeasure { get; }
    void SetMode(int mode);
    int? CoolDown(double maxSeconds, Func<bool> stop);
    CpuCurvePoint Measure(double seconds);
}

/// <summary>A CPU de verdade, com o plano de energia do Equilibrado ativo.</summary>
public sealed class RealCpuBackend : ICpuBackend
{
    private readonly AsusAcpi? _asus;
    private readonly bool _meter;

    public RealCpuBackend(AsusAcpi? asus, string schemeGuid)
    {
        _asus = asus;
        PowerPlans.Activate(schemeGuid);
        using var s = new CpuSensors();
        _meter = s.HasPowerMeter;
    }

    public bool HasModes => _asus is not null;
    public bool CanMeasure => _meter;

    public void SetMode(int mode)
    {
        if (_asus is null) return;
        _asus.SetMode(mode);
        Thread.Sleep(2000);
    }

    private int? Temp()
    {
        try { return _asus?.CpuTemp(); } catch (Exception) { return null; }
    }

    public int? CoolDown(double maxSeconds, Func<bool> stop)
    {
        var sw = Stopwatch.StartNew();
        int? t = Temp();
        while (t is int v && v > CpuCurve.CoolC && sw.Elapsed.TotalSeconds < maxSeconds && !stop())
        {
            Thread.Sleep(2000);
            t = Temp();
        }
        return t;
    }

    public CpuCurvePoint Measure(double seconds)
    {
        var watts = new List<double>();
        var temps = new List<int>();
        var mhz = new List<int>();
        using var done = new ManualResetEventSlim();
        var sampler = new Thread(() =>
        {
            using var cpu = new CpuSensors();
            if (done.Wait(4000)) return;                    // os primeiros segundos têm o pico curto de turbo
            cpu.Sample();
            while (!done.Wait(1000))
            {
                var (_, m, w) = cpu.Sample();
                if (w is double ww && ww > 0) watts.Add(ww);
                if (m is int mm && mm > 0) mhz.Add(mm);
                if (Temp() is int t && t > 0) temps.Add(t);
            }
        }) { IsBackground = true };
        sampler.Start();
        var r = CpuLoad.Run(seconds);
        done.Set();
        sampler.Join(3000);
        return new CpuCurvePoint
        {
            Rate = Math.Round(r.Mips, 2),
            Watts = watts.Count > 0 ? Math.Round(watts.Average(), 1) : null,
            Temp = temps.Count > 0 ? temps.Max() : null,
            Mhz = mhz.Count > 0 ? (int)mhz.Average() : null,
            Balance = Math.Round(r.Balance, 2),
        };
    }
}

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
        var watts = new List<double>();
        var temps = new List<int>();
        using var done = new ManualResetEventSlim();
        var sampler = new Thread(() =>
        {
            using var cpu = new CpuSensors();
            if (done.Wait(5000)) return;
            cpu.Sample();
            while (!done.Wait(1000))
            {
                if (cpu.Sample().Watts is double w && w > 0) watts.Add(w);
                try { if (asus?.CpuTemp() is int t && t > 0) temps.Add(t); } catch (Exception) { }
            }
        }) { IsBackground = true };
        sampler.Start();
        var r = CpuLoad.Run(seconds, stop: stop);
        done.Set();
        sampler.Join(3000);
        int? after = temps.Count > 0 ? temps.Max() : asus?.CpuTemp();
        double? power = watts.Count > 0 ? Math.Round(watts.Average(), 1) : null;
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
