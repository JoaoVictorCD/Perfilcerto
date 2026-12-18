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
public sealed record OptimizeProgress(string Phase, string Status, TuneStep? Step = null, SweepPoint? Point = null,
                                      CpuCurvePoint? CpuPoint = null);

public sealed class OptimizeOutcome
{
    public string Result { get; set; } = "erro";
    public string Message { get; set; } = "";
    public string Folder { get; set; } = "";
    public int CoreOffset { get; set; }
    public int MemOffset { get; set; }
    public int EconomyCap { get; set; }
    public int BalancedCap { get; set; }
    /// <summary>Os perfis foram gravados: falta aplicar o perfil ApplyProfile.</summary>
    public bool ProfilesSaved { get; set; }
    public string ApplyProfile { get; set; } = ProfileNames.Equilibrado;
    /// <summary>Resumo da curva da CPU, quando ela rodou.</summary>
    public string CpuMessage { get; set; } = "";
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
        using var noEco = PowerThrottling.Off();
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
            string? error = PrepareGpu(nvml, fast, report, L, progress, Stop, out stress, out var backend);
            if (error is not null) return Finish(report, outcome, "erro", error, L);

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
            if (result.Status == "ok" && (core > 0 || mem > 0))
                (core, mem) = Confirm3D(backend, nvml, core, mem, fast, L, progress, Stop, report);
            if (Stop())
                return Finish(report, outcome, "cancelado", "Teste cancelado durante a confirmação 3D.", L);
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
            // Curva da CPU: o modo da ASUS do Equilibrado (Silencioso ou Equilibrado).
            var curve = RunCurve(asus, saved[ProfileNames.Equilibrado], fast, backend, core, mem, balCap.Value, L, progress, Stop);
            if (curve is not null)
            {
                report.Data["eficiencia_cpu"] = curve.Report;
                if (curve.AsusMode is int asusMode) saved[ProfileNames.Equilibrado].AsusMode = asusMode;
                outcome.CpuMessage = curve.Message;
            }
            if (Stop())
                return Finish(report, outcome, "cancelado", "Teste cancelado durante a curva da CPU.", L);
            progress(new OptimizeProgress("cpu", "Validando a CPU no perfil Desempenho..."));
            report.Data["cpu"] = CpuCurve.Validate(asus, saved[ProfileNames.Desempenho], fast, L, Stop);
            if (Stop())
                return Finish(report, outcome, "cancelado", "Teste cancelado durante a validação da CPU.", L);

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
                        $"Economia até {CapText(ecoCap.Value)}, Equilibrado até {CapText(balCap.Value)}, " +
                        $"modo {AsusModes.Display(saved[ProfileNames.Equilibrado].AsusMode ?? AsusModes.Balanced)} da ASUS no Equilibrado.",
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

    /// <summary>
    /// Confirmação 3D: o teste de cálculo (CUDA) não usa a parte da placa que desenha (rasterizador,
    /// texturas, escrita de pixels). Com os offsets finais, roda a cena 3D e compara um quadro fixo com
    /// o desenhado no clock de fábrica; um artefato ou queda do driver recua núcleo e memória
    /// alternadamente, até passar.
    /// </summary>
    private static (int Core, int Mem) Confirm3D(GpuBackend backend, Nvml nvml, int core, int mem, bool fast, Action<string> log,
                                                 Action<OptimizeProgress> progress, Func<bool> stop, OptimizationReport report)
    {
        int seconds = fast ? 60 : 120;
        var rounds = new JsonArray();
        report.Data["confirmacao_3d"] = rounds;
        Render3D? r3d = null;
        string turn = "core";
        try
        {
            for (int attempt = 0; attempt < 10 && !stop(); attempt++)
            {
                if (r3d is null)
                {
                    backend.Apply(0, 0);                 // a referência é desenhada no clock de fábrica
                    r3d = Render3D.TryOpen(out string error);
                    if (r3d is null || !r3d.IsNvidia)
                    {
                        log($"Confirmação 3D pulada: {(r3d is null ? error : "a placa NVIDIA não está disponível para o Direct3D")}.");
                        return (core, mem);
                    }
                    r3d.MakeReference();
                }
                progress(new OptimizeProgress("render3d", $"Confirmação 3D: núcleo +{core}, memória +{mem} MHz, {seconds} s"));
                log($"Confirmação 3D (Direct3D 11) com núcleo +{core}, memória +{mem} por {seconds} s...");
                backend.Apply(core, mem);
                // Metade no sombreamento (o que mais esquenta e pega clock instável), metade na geometria.
                var shading = r3d.Run(Render3DScene.Sombreamento, seconds / 2.0, () => GpuReading.Read(nvml), backend.TempStop, stop);
                var geometry = shading.Ok && !stop()
                    ? r3d.Run(Render3DScene.Geometria, seconds / 2.0, () => GpuReading.Read(nvml), backend.TempStop, stop) : null;
                var r = geometry is { Ok: false } ? geometry : shading;
                int temp = Math.Max(shading.MaxGpuTemp, geometry?.MaxGpuTemp ?? 0), checks = shading.Checks + (geometry?.Checks ?? 0);
                rounds.Add(new JsonObject
                {
                    ["core"] = core, ["mem"] = mem, ["ok"] = r.Ok, ["motivo"] = r.Reason, ["fps_gt2"] = shading.AvgFps,
                    ["fps_gt1"] = geometry?.AvgFps, ["fps_1pct"] = Math.Min(shading.LowFps, geometry?.LowFps ?? shading.LowFps),
                    ["temp"] = temp, ["gpu_w"] = shading.AvgGpuW, ["gpu_mhz"] = shading.AvgCoreMhz, ["conferencias"] = checks,
                });
                report.Save();
                log($"  sombreamento {shading.AvgFps:0} FPS, geometria {geometry?.AvgFps ?? 0:0} FPS, {temp} °C, {shading.AvgGpuW:0} W, " +
                    $"{checks} conferências" + (r.Ok ? ": aprovado." : $": {r.Detail}"));
                if (r.Ok || r.Reason == "temperatura" || stop()) break;
                if (r.Reason == "driver")
                {
                    r3d.Dispose();                       // o dispositivo Direct3D morre junto com o driver
                    r3d = null;
                    backend.Recover();
                }
                if (turn == "core" && core > 0) core = Math.Max(0, core - Limits.CoreFineMhz);
                else if (mem > 0) mem = Math.Max(0, mem - Limits.MemFineMhz);
                else core = Math.Max(0, core - Limits.CoreFineMhz);
                turn = turn == "core" ? "mem" : "core";
                if (core == 0 && mem == 0) break;
                log($"  Recuando para núcleo +{core}, memória +{mem}.");
            }
            return (core, mem);
        }
        finally
        {
            r3d?.Dispose();
            backend.Apply(0, 0);
        }
    }

    /// <summary>NVML pronta e o teste CUDA calibrado. Devolve o erro, ou null.</summary>
    private static string? PrepareGpu(Nvml nvml, bool fast, OptimizationReport report, Action<string> log,
                                      Action<OptimizeProgress> progress, Func<bool> stop, out GpuStress? stress, out GpuBackend backend)
    {
        string name = nvml.Name(), drv = nvml.DriverVersion();
        log($"GPU: {name} | driver {drv}");
        report.Data["gpu"] = name;
        report.Data["driver"] = drv;
        report.Data["rapido"] = fast;
        report.Save();
        stress = null;
        backend = null!;
        if (int.TryParse(drv.Split('.')[0], out int major) && major < 555)
            return "O ajuste de clock precisa do driver NVIDIA 555 ou mais novo.";
        progress(new OptimizeProgress("preparo", "Preparando o teste da GPU..."));
        nvml.ResetAll();
        stress = new GpuStress { StopCheck = stop };
        log("Calibrando o teste...");
        stress.Calibrate();
        stress.MakeReference();
        backend = new GpuBackend(nvml, stress, log);
        log($"Limite de temperatura da GPU neste teste: {backend.TempStop} °C");
        return null;
    }

    /// <summary>A curva da CPU com a conferência da GPU (offsets e limite do Equilibrado). null = não se aplica.</summary>
    private static CpuCurve.Outcome? RunCurve(AsusAcpi? asus, Profile balanced, bool fast, GpuBackend? backend, int core, int mem,
                                              int balCap, Action<string> log, Action<OptimizeProgress> progress, Func<bool> stop)
    {
        if (asus is null || !Capabilities.Load().Allowed("asus_modos") || !asus.ModeSupported())
        {
            log("Curva da CPU: sem os modos da ASUS; o Equilibrado fica com o ajuste padrão da CPU.");
            return null;
        }
        if (string.IsNullOrEmpty(balanced.SchemeGuid) || !PowerPlans.Exists(balanced.SchemeGuid))
        {
            log("Curva da CPU: o plano de energia do Equilibrado não existe; a curva foi pulada.");
            return null;
        }
        progress(new OptimizeProgress("cpu", "Curva da CPU: esfriando e medindo nos modos Equilibrado e Silencioso..."));
        Func<int, double?>? gpuCheck = null;
        if (backend is not null)
            gpuCheck = mode =>
            {
                try
                {
                    progress(new OptimizeProgress("cpu", $"Curva da CPU: placa de vídeo no modo {AsusModes.Display(mode)}..."));
                    asus.SetMode(mode);
                    Thread.Sleep(2000);
                    backend.Apply(core, mem);
                    var o = backend.Measure(balCap, fast ? 15 : 25);
                    return o.Ok ? o.AluRate : null;
                }
                catch (Exception ex) when (ex is NvmlException or CudaException)
                {
                    return null;
                }
            };
        try
        {
            var cpuBackend = new RealCpuBackend(asus, balanced.SchemeGuid);
            return CpuCurve.Sweep(cpuBackend, fast, log, p => progress(new OptimizeProgress("cpu", "", CpuPoint: p)), stop, gpuCheck);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log($"  A curva da CPU falhou ({ex.Message}); o Equilibrado fica como está.");
            var o = new CpuCurve.Outcome { Message = $"A curva da CPU falhou: {ex.Message}" };
            return o;
        }
        finally
        {
            try { backend?.Apply(0, 0); } catch (Exception) { }
        }
    }

    /// <summary>Só a curva da CPU (uns 5 min): decide o modo da ASUS do Equilibrado sem refazer o ajuste da GPU.</summary>
    public static OptimizeOutcome RunCpuCurveOnly(bool fast, AsusAcpi? asus, GpuHolder gpu, string version,
                                                  Action<string> log, Action<OptimizeProgress> progress, CancellationToken ct)
    {
        var report = new OptimizationReport(version, "curva_cpu");
        var outcome = new OptimizeOutcome { Folder = report.Folder, ApplyProfile = Config.Load().ActiveProfile ?? ProfileNames.Equilibrado };
        void L(string m)
        {
            report.Log(m);
            log(m);
        }
        bool Stop() => ct.IsCancellationRequested;
        GpuStress? stress = null;
        Dictionary<string, Profile>? saved = null;
        using var noEco = PowerThrottling.Off();
        try
        {
            var cfg = Config.Load();
            var profiles = cfg.Profiles;
            if (!profiles.TryGetValue(ProfileNames.Equilibrado, out var balanced))
                return Finish(report, outcome, "erro", "Ainda não há perfis do PerfilCerto: rode a otimização completa primeiro.", L);
            L($"Curva da CPU {(fast ? "rápida" : "completa")} iniciada (o ajuste da GPU não muda).");
            GpuBackend? backend = null;
            if (gpu.Parked && asus is not null)
            {
                progress(new OptimizeProgress("preparo", "Religando a placa de vídeo dedicada (modo Eco)..."));
                L("Religando a placa dedicada (estava no modo Eco) para conferir a GPU no modo Silencioso...");
                GpuEco.Disable(asus, gpu);
            }
            if ((gpu.Get() ?? gpu.Acquire(new[] { 1, 2 })) is Nvml nvml)
            {
                string? error = PrepareGpu(nvml, fast, report, L, progress, Stop, out stress, out var b);
                if (error is null) backend = b;
                else L($"  {error} A conferência da GPU foi pulada.");
            }
            var curve = RunCurve(asus, balanced, fast, backend, balanced.CoreOffset, balanced.MemOffset, balanced.GpuClockCapMhz,
                                 L, progress, Stop);
            if (Stop()) return Finish(report, outcome, "cancelado", "Curva da CPU cancelada: nada mudou.", L);
            if (curve is null) return Finish(report, outcome, "sem-suporte", "Este notebook não tem os modos da ASUS: nada mudou.", L);
            report.Data["eficiencia_cpu"] = curve.Report;
            outcome.CpuMessage = curve.Message;
            if (curve.AsusMode is not int mode)
                return Finish(report, outcome, "invalido", curve.Message, L);
            balanced.AsusMode = mode;
            saved = new Dictionary<string, Profile> { [ProfileNames.Equilibrado] = balanced };
            cfg.SetProfiles(saved);
            cfg.Save();
            outcome.ProfilesSaved = true;
            return Finish(report, outcome, "ok", curve.Message, L);
        }
        catch (Exception ex)
        {
            Log.Error("Curva da CPU falhou", ex);
            return Finish(report, outcome, "erro", $"{ex.GetType().Name}: {ex.Message}", L);
        }
        finally
        {
            stress?.Dispose();
            try { gpu.Get()?.ResetAll(); } catch (Exception) { }
            report.Finish(saved);
        }
    }

    public sealed record LastRun(string Folder, string When, string Version, string Result, string Message);

    /// <summary>A otimização mais recente (desta versão ou da Python).</summary>
    public static LastRun? LoadLast()
    {
        foreach (var (dir, d) in Files.ReportsNewestFirst(t => t is null or "otimizacao" or "curva_cpu"))
        {
            string when = DateTime.TryParse((string?)d["inicio"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
                ? t.ToString("dd/MM/yyyy HH:mm") : (string?)d["inicio"] ?? "";
            return new LastRun(dir, when, (string?)d["versao"] ?? "?", (string?)d["resultado"] ?? "?", (string?)d["mensagem"] ?? "");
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

    public OptimizationReport(string version, string kind = "otimizacao")
    {
        string id = _started.ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture);
        Folder = Path.Combine(Paths.DataDir, "relatorios", id);
        Directory.CreateDirectory(Folder);
        Data = new JsonObject
        {
            ["id"] = id, ["tipo"] = kind, ["versao"] = version,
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
            Files.WriteAtomic(Path.Combine(Folder, "relatorio.json"), Data.ToJsonString(Config.JsonOptions));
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
