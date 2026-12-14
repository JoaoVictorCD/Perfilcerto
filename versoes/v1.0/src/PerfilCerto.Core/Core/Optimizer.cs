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

/// <summary>A GPU de verdade vista pelo algoritmo: NVML + estresse CUDA + log do Windows.</summary>
public sealed class GpuBackend : ITuneBackend
{
    private readonly Nvml _nvml;
    private readonly GpuStress _stress;
    private readonly Action<string> _log;
    public int TempStop { get; }

    public GpuBackend(Nvml nvml, GpuStress stress, Action<string> log)
    {
        _nvml = nvml;
        _stress = stress;
        _log = log;
        TempStop = Limits.EffectiveGpuTempStop(nvml.SlowdownTemperature());
    }

    public (OffsetRange Core, OffsetRange Mem) Ranges()
    {
        try
        {
            var core = _nvml.GetOffset(Nvml.ClockGraphics);
            var mem = _nvml.GetOffset(Nvml.ClockMem);
            return (new OffsetRange(core.Min, core.Max), new OffsetRange(mem.Min, mem.Max));
        }
        catch (NvmlException ex) when (ex.NotSupported)
        {
            return (new OffsetRange(0, 0), new OffsetRange(0, 0));
        }
    }

    public void Apply(int core, int mem)
    {
        _nvml.SetOffset(Nvml.ClockGraphics, core);
        _nvml.SetOffset(Nvml.ClockMem, mem);
        Thread.Sleep(1000);                                  // dá tempo para o driver aplicar
    }

    private (int, double, int) Sample() =>
        (_nvml.Temperature() ?? 0, _nvml.PowerW() ?? 0, _nvml.ClockMhz() ?? 0);

    public Outcome Stress(double seconds)
    {
        var sw = Stopwatch.StartNew();
        var r = _stress.Run(seconds, Sample, TempStop);
        // Uma queda do driver pode não aparecer como erro do CUDA: confere o log do Windows.
        if (r.Ok && Diagnostics.CountDisplayResets((long)sw.Elapsed.TotalMilliseconds + 5000) > 0)
        {
            r.Ok = false;
            r.Reason = "driver";
            r.Details.Add("O Windows registrou uma reinicialização do driver de vídeo.");
        }
        _log($"    {r.MaxGpuTemp} °C, {r.AvgPowerW:0} W, {r.MaxCoreMhz} MHz, banda {r.BandwidthGbps ?? 0:0} GB/s" +
             (r.Details.Count > 0 ? " — " + string.Join("; ", r.Details) : ""));
        return new Outcome(r.Ok, r.Reason, r.BandwidthGbps, r.MaxGpuTemp)
        {
            MaxCoreMhz = r.MaxCoreMhz, AluRate = r.AluRate, AvgPowerW = r.AvgPowerW,
        };
    }

    /// <summary>Estresse com o clock máximo limitado (varredura de eficiência). NvmlException se a GPU recusar.</summary>
    public Outcome Measure(int capMhz, double seconds)
    {
        if (capMhz > 0) _nvml.LockMaxClock(capMhz);
        try
        {
            return Stress(seconds);
        }
        finally
        {
            _nvml.ResetLockedClock();
        }
    }

    public void Recover()
    {
        _log("  O driver de vídeo reiniciou (esperado neste teste). Recuperando...");
        _stress.Reopen();                                    // a referência continua valendo
    }
}

/// <summary>Um ponto da varredura de eficiência (nomes da versão Python).</summary>
public sealed class SweepPoint
{
    [JsonPropertyName("frac")] public double Frac { get; set; }
    [JsonPropertyName("cap")] public int Cap { get; set; }
    [JsonPropertyName("ok")] public bool Ok { get; set; }
    [JsonPropertyName("reason")] public string Reason { get; set; } = "";
    [JsonPropertyName("clock")] public int Clock { get; set; }
    [JsonPropertyName("rate")] public double Rate { get; set; }
    [JsonPropertyName("watts")] public double Watts { get; set; }
    [JsonPropertyName("temp")] public int Temp { get; set; }
    [JsonPropertyName("perf_pct")] public double? PerfPct { get; set; }
    [JsonPropertyName("eff")] public double? Eff { get; set; }
}

/// <summary>O que a janela recebe enquanto a otimização roda.</summary>
public sealed record OptimizeProgress(string Phase, string Status, TuneStep? Step = null, SweepPoint? Point = null);

public sealed class OptimizeOutcome
{
    public string Result { get; set; } = "erro";
    public string Message { get; set; } = "";
    public string Folder { get; set; } = "";
    public int CoreOffset { get; set; }
    public int MemOffset { get; set; }
    public int EconomyCap { get; set; }
    public int BalancedCap { get; set; }
    /// <summary>Os perfis foram gravados: falta aplicar o Equilibrado.</summary>
    public bool ProfilesSaved { get; set; }
}

/// <summary>
/// A otimização da GPU (port de engine.optimize): ajuste do offset (Tuner), varredura de
/// eficiência que define os limites de clock do Economia e do Equilibrado, e os perfis
/// gravados no config.json. A parte da CPU (planos de energia, modo da ASUS do Equilibrado
/// medido pela curva da CPU) é mantida como está; sem perfis anteriores, usa os padrões.
/// </summary>
public static class Optimizer
{
    public static string PhaseName(string phase) => phase switch
    {
        "baseline" => "Clock de fábrica",
        "core" => "Núcleo",
        "mem" => "Memória",
        "confirm" => "Confirmação",
        "eficiencia" => "Eficiência",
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

    /// <summary>Roda tudo. Longo (20 a 60 min): chame fora da thread da janela.</summary>
    public static OptimizeOutcome Run(bool fast, AsusAcpi? asus, GpuHolder gpu, string version,
                                      Action<string> log, Action<OptimizeProgress> progress, CancellationToken ct)
    {
        var report = new OptimizationReport(version);
        var outcome = new OptimizeOutcome { Folder = report.Folder };
        void L(string m)
        {
            report.Log(m);
            log(m);
        }
        bool Stop() => ct.IsCancellationRequested;
        GpuStress? stress = null;
        Dictionary<string, Profile>? saved = null;
        try
        {
            L($"Otimização {(fast ? "rápida" : "completa")} iniciada.");
            if (gpu.Parked && asus is not null)
            {
                progress(new OptimizeProgress("preparo", "Religando a placa de vídeo dedicada (modo Eco)..."));
                L("Religando a placa dedicada (estava no modo Eco)...");
                GpuEco.Disable(asus, gpu);
            }
            if (asus is not null && Capabilities.Load().Allowed("asus_modos") && asus.ModeSupported() && asus.SetMode(AsusModes.Turbo))
                L("Modo Turbo da ASUS durante o teste da GPU (ventoinhas no máximo de fábrica).");

            var nvml = gpu.Get() ?? gpu.Acquire(new[] { 1, 2 });
            if (nvml is null)
                return Finish(report, outcome, "sem-gpu", "Sem GPU NVIDIA disponível: nada foi alterado.", L);
            string name = nvml.Name(), drv = nvml.DriverVersion();
            L($"GPU: {name} | driver {drv}");
            report.Data["gpu"] = name;
            report.Data["driver"] = drv;
            report.Data["rapido"] = fast;
            report.Save();
            if (int.TryParse(drv.Split('.')[0], out int major) && major < 555)
                return Finish(report, outcome, "erro", "O ajuste de clock precisa do driver NVIDIA 555 ou mais novo.", L);

            progress(new OptimizeProgress("preparo", "Preparando o teste da GPU..."));
            nvml.ResetAll();
            stress = new GpuStress { StopCheck = Stop };
            L("Calibrando o teste...");
            stress.Calibrate();
            stress.MakeReference();
            var backend = new GpuBackend(nvml, stress, L);
            L($"Limite de temperatura da GPU neste teste: {backend.TempStop} °C");

            var cp = new Checkpoint(Checkpoint.DefaultPath);
            if (cp.InProgress) L("Continuando a otimização anterior, de onde parou.");
            var steps = (JsonArray)report.Data["passos"]!;
            var tuner = new Tuner(backend, cp, fast ? 30 : 60, fast ? 180 : 300, L,
                (phase, step, seconds) =>
                {
                    if (step is null)
                    {
                        var t = cp.Data["testing"];
                        progress(new OptimizeProgress(phase, $"{PhaseName(phase)}: núcleo +{(int?)t?["core"]}, " +
                                                             $"memória +{(int?)t?["mem"]} MHz, {seconds:0} s"));
                    }
                    else
                    {
                        steps.Add(JsonSerializer.SerializeToNode(step));
                        report.Save();
                        progress(new OptimizeProgress(phase, "", step));
                    }
                }, Stop);
            var sw = Stopwatch.StartNew();
            var result = tuner.Run();
            L($"Ajuste terminado em {sw.Elapsed.TotalMinutes:0} min: {result.Status}");
            if (result.Message != "") L(result.Message);
            report.Data["resultado"] = result.Status;
            report.Data["mensagem"] = result.Message;
            report.Data["limite_nucleo"] = result.CoreLimit;
            report.Data["limite_memoria"] = result.MemLimit;
            report.Data["passos"] = JsonSerializer.SerializeToNode(result.Steps);
            if (result.Status == "cancelado")
            {
                report.Data["final_nucleo"] = 0;
                report.Data["final_memoria"] = 0;
                return Finish(report, outcome, "cancelado", result.Message, L);
            }
            int core = 0, mem = 0;
            if (result.Status is not ("instavel-de-fabrica" or "sem-suporte"))
                (core, mem) = (result.CoreFinal, result.MemFinal);
            report.Data["final_nucleo"] = core;
            report.Data["final_memoria"] = mem;
            report.Save();

            // Varredura de eficiência: define os limites do Economia e do Equilibrado.
            int maxClock = nvml.MaxClockMhz() ?? 0;
            int fmax = result.Steps.Where(s => s.Ok && s.Core == core).Select(s => s.MaxCoreMhz).DefaultIfEmpty(0).Max();
            if (fmax <= 0) fmax = maxClock;
            var sweep = new JsonObject { ["pontos"] = new JsonArray(), ["suportado"] = false, ["motivo"] = "Varredura não executada." };
            int? ecoCap = null, balCap = null;
            if (result.Status is "ok" or "sem-suporte" or "temperatura" && fmax > 0)
                (sweep, ecoCap, balCap) = EfficiencySweep(backend, core, mem, fmax, fast ? 15 : Limits.SweepSeconds, L, progress, Stop, report);
            if (Stop())
                return Finish(report, outcome, "cancelado", "Teste cancelado durante a varredura.", L);
            report.Data["eficiencia"] = sweep;
            if (ecoCap is null || balCap is null)
                (ecoCap, balCap) = FallbackCaps(maxClock);

            // Perfis
            progress(new OptimizeProgress("perfis", "Gravando os perfis..."));
            var cfg = Config.Load();
            saved = BuildProfiles(cfg.Profiles, core, mem, ecoCap.Value, balCap.Value);
            foreach (var (key, p) in saved)
            {
                if (string.IsNullOrEmpty(p.SchemeGuid) || !PowerPlans.Exists(p.SchemeGuid))
                {
                    var g = PowerPlans.Create($"PerfilCerto - {ProfileNames.Display(key)}");
                    if (g is Guid guid)
                    {
                        p.SchemeGuid = guid.ToString();
                        var skipped = PowerPlans.WriteCpuPolicy(guid, p.BoostMode, p.Epp, p.Sched, p.CpuFreqCapMhz);
                        if (skipped.Count > 0) L($"  {ProfileNames.Display(key)}: o Windows não oferece {string.Join(", ", skipped)}.");
                    }
                }
            }
            cfg.SetProfiles(saved);
            cfg.Root["formato_perfis"] = 4;
            cfg.ActiveProfile = ProfileNames.Equilibrado;
            cfg.Source = Config.SourcePerfilCerto;              // otimizar = usar os perfis do PerfilCerto
            cfg.Save();
            cp.Clear();
            outcome.CoreOffset = core;
            outcome.MemOffset = mem;
            outcome.EconomyCap = ecoCap.Value;
            outcome.BalancedCap = balCap.Value;
            outcome.ProfilesSaved = true;
            string msg = result.Status switch
            {
                "ok" => $"Núcleo +{core} MHz e memória +{mem} MHz (com margem de segurança). " +
                        $"Economia até {CapText(ecoCap.Value)}, Equilibrado até {CapText(balCap.Value)}.",
                _ => result.Message,
            };
            return Finish(report, outcome, result.Status, msg, L);
        }
        catch (Exception ex)
        {
            Log.Error("Otimização falhou", ex);
            try { gpu.Get()?.ResetAll(); } catch (Exception) { }
            return Finish(report, outcome, "erro", $"{ex.GetType().Name}: {ex.Message}", L);
        }
        finally
        {
            stress?.Dispose();
            report.Finish(saved);
        }
    }

    public sealed record LastRun(string Folder, string When, string Version, string Result, string Message);

    /// <summary>A otimização mais recente (desta versão ou da Python).</summary>
    public static LastRun? LoadLast()
    {
        string root = Path.Combine(Paths.DataDir, "relatorios");
        if (!Directory.Exists(root)) return null;
        foreach (var dir in Directory.GetDirectories(root).OrderByDescending(d => Path.GetFileName(d), StringComparer.Ordinal))
        {
            try
            {
                string file = Path.Combine(dir, "relatorio.json");
                if (!File.Exists(file) || JsonNode.Parse(File.ReadAllText(file)) is not JsonObject d) continue;
                if ((string?)d["tipo"] is not (null or "otimizacao")) continue;
                string when = DateTime.TryParse((string?)d["inicio"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
                    ? t.ToString("dd/MM/yyyy HH:mm") : (string?)d["inicio"] ?? "";
                return new LastRun(dir, when, (string?)d["versao"] ?? "?", (string?)d["resultado"] ?? "?", (string?)d["mensagem"] ?? "");
            }
            catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException) { }
        }
        return null;
    }

    private static string CapText(int cap) => cap > 0 ? $"{cap} MHz" : "sem limite";

    private static OptimizeOutcome Finish(OptimizationReport report, OptimizeOutcome o, string result, string message, Action<string> log)
    {
        report.Data["resultado"] = result;
        report.Data["mensagem"] = message;
        o.Result = result;
        o.Message = message;
        log(message);
        return o;
    }

    private static (JsonObject Sweep, int? Eco, int? Bal) EfficiencySweep(GpuBackend backend, int core, int mem, int fmax, double seconds,
        Action<string> log, Action<OptimizeProgress> progress, Func<bool> stop, OptimizationReport report)
    {
        var fracs = Limits.SweepFractions;
        var points = new List<SweepPoint>();
        var live = new JsonArray();
        report.Data["eficiencia"] = new JsonObject { ["pontos"] = live };
        log($"Varredura de eficiência: {fracs.Length} limites de clock, {seconds:0} s cada (clock máximo medido: {fmax} MHz).");
        backend.Apply(core, mem);
        for (int i = 0; i < fracs.Length; i++)
        {
            if (stop()) break;
            double frac = fracs[i];
            int cap = frac == 1.0 ? 0 : (int)(fmax * frac);
            progress(new OptimizeProgress("eficiencia", $"Eficiência {i + 1} de {fracs.Length}: {CapText(cap)}, {seconds:0} s"));
            log($"Testando limite {CapText(cap)}...");
            Outcome o;
            try
            {
                o = backend.Measure(cap, seconds);
            }
            catch (NvmlException ex)
            {
                log($"  A GPU não aceita limitar o clock ({ex.Message}). Usando limites por regra.");
                backend.Apply(0, 0);
                return (new JsonObject
                {
                    ["pontos"] = JsonSerializer.SerializeToNode(points), ["suportado"] = false,
                    ["motivo"] = "A GPU não aceitou limitar o clock; limites calculados por regra.",
                }, null, null);
            }
            var p = new SweepPoint
            {
                Frac = frac, Cap = cap, Ok = o.Ok, Reason = o.Reason, Clock = o.MaxCoreMhz,
                Rate = o.AluRate, Watts = o.AvgPowerW, Temp = o.MaxGpuTemp,
            };
            points.Add(p);
            live.Add(JsonSerializer.SerializeToNode(p));
            report.Save();
            if (!o.Ok && o.Reason == "driver")
            {
                backend.Recover();
                backend.Apply(core, mem);
            }
            progress(new OptimizeProgress("eficiencia", "", null, p));
        }
        backend.Apply(0, 0);
        var (eco, bal, why) = ChooseCaps(points);
        log("  " + why);
        return (new JsonObject
        {
            ["pontos"] = JsonSerializer.SerializeToNode(points), ["suportado"] = true,
            ["economia_cap"] = eco, ["equilibrado_cap"] = bal, ["motivo"] = why,
        }, eco, bal);
    }
}

/// <summary>Relatório da otimização em relatorios/AAAA-MM-DD_HHMMSS, gravado a cada passo
/// (o mesmo formato da versão Python, que também o lista).</summary>
public sealed class OptimizationReport
{
    private readonly DateTime _started = DateTime.Now;
    public string Folder { get; }
    public JsonObject Data { get; }

    public OptimizationReport(string version)
    {
        string id = _started.ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture);
        Folder = Path.Combine(Paths.DataDir, "relatorios", id);
        Directory.CreateDirectory(Folder);
        Data = new JsonObject
        {
            ["id"] = id, ["tipo"] = "otimizacao", ["versao"] = version,
            ["inicio"] = _started.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
            ["resultado"] = "em-andamento", ["passos"] = new JsonArray(),
        };
        Save();
    }

    public void Log(string message)
    {
        try { File.AppendAllText(Path.Combine(Folder, "log.txt"), $"[{DateTime.Now:HH:mm:ss}] {message}\n", Encoding.UTF8); }
        catch (IOException) { }
    }

    public void Save()
    {
        Data["duracao_min"] = Math.Round((DateTime.Now - _started).TotalMinutes, 1);
        try
        {
            string tmp = Path.Combine(Folder, "relatorio.json.tmp");
            File.WriteAllText(tmp, Data.ToJsonString(Config.JsonOptions), new UTF8Encoding(false));
            File.Move(tmp, Path.Combine(Folder, "relatorio.json"), overwrite: true);
            File.WriteAllText(Path.Combine(Folder, "relatorio.txt"), Text(Data), Encoding.UTF8);
        }
        catch (IOException) { }
    }

    public void Finish(Dictionary<string, Profile>? profiles)
    {
        Data["fim"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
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
