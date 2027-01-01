using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using PerfilCerto.Hardware;

namespace PerfilCerto.Core;

/// <summary>
/// A otimização da GPU (port de engine.optimize): ajuste do offset (Tuner), varredura de
/// eficiência que define os limites de clock do Economia e do Equilibrado, e os perfis
/// gravados no config.json. A parte da CPU (planos de energia, modo da ASUS do Equilibrado
/// medido pela curva da CPU) é mantida como está; sem perfis anteriores, usa os padrões.
/// </summary>
public static partial class Optimizer
{
    /// <summary>Roda tudo. Longo (20 a 60 min): chame fora da thread da janela.</summary>
    public static OptimizeOutcome Run(bool fast, AsusAcpi? asus, GpuHolder gpu, string version,
                                      Action<string> log, Action<OptimizeProgress> progress, CancellationToken ct)
    {
        if (!TestedModel.WritesAllowed) return Blocked();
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
        Guid? firstPlan = null;                                // sem perfil anterior, a janela não tem para qual voltar
        // Parou sem gravar: o relatório não pode mostrar ajuste nem perfis como usados
        OptimizeOutcome NotSaved(string status, string message)
        {
            saved = null;
            outcome.CpuMessage = "";                           // "Equilibrado no Silencioso" também não valeu
            report.Data["final_nucleo"] = 0;
            report.Data["final_memoria"] = 0;
            return Finish(report, outcome, status, message, L);
        }
        using var noEco = PowerThrottling.Off();
        try
        {
            if (Config.Load().ActiveProfile is null) firstPlan = PowerPlans.Active();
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
            if (!SavesProfiles(result.Status)) return NotSaved(result.Status, result.Message);
            int core = result.CoreFinal, mem = result.MemFinal;            // zero quando a placa não aceita ajuste
            if (core > 0 || mem > 0)
            {
                string confirmed;
                (core, mem, confirmed) = Confirm3D(backend, nvml, cp, core, mem, fast, L, progress, Stop, report);
                if (Stop())
                    return NotSaved("cancelado", "Teste cancelado durante a confirmação 3D.");
                if (!SavesProfiles(confirmed))
                    return NotSaved(confirmed, Tuner.StopMessage(confirmed));
            }
            report.Data["final_nucleo"] = core;
            report.Data["final_memoria"] = mem;
            report.Save();

            // Varredura de eficiência: define os limites do Economia e do Equilibrado.
            int maxClock = nvml.MaxClockMhz() ?? 0;
            int fmax = result.Steps.Where(s => s.Ok && s.Core == core).Select(s => s.MaxCoreMhz).DefaultIfEmpty(0).Max();
            if (fmax <= 0) fmax = maxClock;
            var sweep = new JsonObject { ["pontos"] = new JsonArray(), ["suportado"] = false, ["motivo"] = "Varredura não executada." };
            int? ecoCap = null, balCap = null;
            if (fmax > 0)
            {
                string swept;
                cp.Begin("eficiencia", core, mem);
                (sweep, ecoCap, balCap, swept) = EfficiencySweep(backend, core, mem, fmax, fast ? 15 : Limits.SweepSeconds, L, progress, Stop, report);
                cp.End();
                if (Stop())
                    return NotSaved("cancelado", "Teste cancelado durante a varredura.");
                swept = AfterFailure(swept, "eficiencia", core, mem, cp);
                if (!SavesProfiles(swept)) return NotSaved(swept, Tuner.StopMessage(swept));
            }
            report.Data["eficiencia"] = sweep;
            if (ecoCap is null || balCap is null)
                (ecoCap, balCap) = FallbackCaps(maxClock);

            // Perfis
            progress(new OptimizeProgress("perfis", "Gravando os perfis..."));
            var cfg = Config.Load();
            cfg.EnsureRead();                                   // sem ler os perfis atuais, os ajustes deles se perderiam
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
            var (curve, card) = RunCurve(asus, saved[ProfileNames.Equilibrado], fast, backend, core, mem, balCap.Value, L, progress, Stop, cp);
            card = AfterFailure(card, "curva", core, mem, cp);
            if (!Stop() && !SavesProfiles(card)) return NotSaved(card, Tuner.StopMessage(card));
            if (curve is not null)
            {
                report.Data["eficiencia_cpu"] = curve.Report;
                if (curve.AsusMode is int asusMode) saved[ProfileNames.Equilibrado].AsusMode = asusMode;
                outcome.CpuMessage = curve.Message;
            }
            if (Stop())
                return NotSaved("cancelado", "Teste cancelado durante a curva da CPU.");
            progress(new OptimizeProgress("cpu", "Validando a CPU no perfil Desempenho..."));
            var cpuCheck = CpuCurve.Validate(asus, saved[ProfileNames.Desempenho], fast, L, Stop);
            report.Data["cpu"] = cpuCheck;
            if (Stop())
                return NotSaved("cancelado", "Teste cancelado durante a validação da CPU.");
            if ((bool?)cpuCheck["ok"] != true)
                return NotSaved("cpu-com-erros", Tuner.StopMessage("cpu-com-erros"));

            cfg = Config.Load();                                // o teste leva minutos: vale a fonte daqui, não a trocada no meio
            cfg.SetProfiles(saved);
            cfg.Root["formato_perfis"] = 4;
            cfg.ActiveProfile = ProfileNames.Equilibrado;
            cfg.Source = Config.SourcePerfilCerto;              // otimizar = usar os perfis do PerfilCerto
            cfg.Save();
            outcome.ProfilesSaved = true;                       // antes de limpar: uma falha ali não desfaz o que já foi gravado
            cp.Clear();
            outcome.CoreOffset = core;
            outcome.MemOffset = mem;
            outcome.EconomyCap = ecoCap.Value;
            outcome.BalancedCap = balCap.Value;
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
            string what = $"{ex.GetType().Name}: {ex.Message}";
            return outcome.ProfilesSaved ? Finish(report, outcome, "erro", what, L) : NotSaved("erro", what);
        }
        finally
        {
            stress?.Dispose();
            if (!outcome.ProfilesSaved && firstPlan is Guid plan) BackToDefault(asus, plan, L);
            report.Finish(saved);
        }
    }

    /// <summary>
    /// Parou sem gravar e não havia perfil ativo: volta o plano de energia do começo e tira a ASUS do Turbo do teste.
    /// O modo anterior não é lido (só há leitura confirmada de que ele existe), então fica o padrão, Equilibrado.
    /// </summary>
    private static void BackToDefault(AsusAcpi? asus, Guid plan, Action<string> log)
    {
        bool planBack = Try(() => PowerPlans.Activate(plan));
        bool modeBack = Try(() => asus is null || !Capabilities.Load().Allowed("asus_modos") || !asus.ModeSupported() ||
                                  asus.SetMode(AsusModes.Balanced));
        if (planBack && modeBack) log("Plano de energia do começo de volta e modo Equilibrado da ASUS.");
        if (!planBack) log("Não deu para voltar o plano de energia: escolha um perfil na janela.");
        if (!modeBack) log("Não deu para voltar o modo da ASUS: escolha um perfil na janela.");

        static bool Try(Func<bool> restore)                     // cada volta é tentada, mesmo se a outra falhar
        {
            try { return restore(); }
            catch (Exception ex)
            {
                Log.Error("Otimização: volta ao padrão falhou", ex);
                return false;
            }
        }
    }

    /// <summary>
    /// Confirmação 3D: o teste de cálculo (CUDA) não usa a parte da placa que desenha (rasterizador,
    /// texturas, escrita de pixels). Com os offsets finais, roda a cena 3D e compara um quadro fixo com
    /// o desenhado no clock de fábrica; um artefato ou queda do driver recua núcleo e memória
    /// alternadamente, até passar.
    /// </summary>
    /// <returns>Os valores aprovados e "ok", ou o motivo da parada: aí nada foi confirmado.</returns>
    private static (int Core, int Mem, string Status) Confirm3D(GpuBackend backend, Nvml nvml, Checkpoint cp, int core, int mem, bool fast, Action<string> log,
                                                 Action<OptimizeProgress> progress, Func<bool> stop, OptimizationReport report)
    {
        int seconds = fast ? 60 : 120;
        var rounds = new JsonArray();
        report.Data["confirmacao_3d"] = rounds;
        Render3D? r3d = null;
        try
        {
            return ConfirmWithBackoff(core, mem, 10, cp, TestOnce, log);

            string TestOnce(int core, int mem)
            {
                if (stop()) return "cancelado";
                if (r3d is null)
                {
                    backend.Apply(0, 0);                 // a referência é desenhada no clock de fábrica
                    r3d = Render3D.TryOpen(out string error);
                    if (r3d is null || !r3d.IsNvidia)
                    {
                        log($"Confirmação 3D pulada: {(r3d is null ? error : "a placa NVIDIA não está disponível para o Direct3D")}.");
                        return "sem-3d";
                    }
                    r3d.MakeReference();
                }
                progress(new OptimizeProgress("render3d", $"Confirmação 3D: núcleo +{core}, memória +{mem} MHz, {seconds} s"));
                log($"Confirmação 3D (Direct3D 11) com núcleo +{core}, memória +{mem} por {seconds} s...");
                var guard = new HeatGuard(() => GpuReading.Read(nvml), required: true);
                if (!guard.CanStart()) return "sem-temperatura";
                bool Halt() => stop() || guard.Lost;
                cp.Begin("render3d", core, mem);
                backend.Apply(core, mem);
                // Metade no sombreamento (o que mais esquenta e pega clock instável), metade na geometria.
                var shading = r3d.Run(Render3DScene.Sombreamento, seconds / 2.0, guard.Read, backend.TempStop, Halt);
                var geometry = shading.Ok && !Halt()
                    ? r3d.Run(Render3DScene.Geometria, seconds / 2.0, guard.Read, backend.TempStop, Halt) : null;
                cp.End();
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
                    $"{checks} conferências" + (!r.Ok ? $": {r.Detail}" : Halt() ? ": interrompido." : ": aprovado."));
                if (stop()) return "cancelado";
                if (r.Ok) return guard.Lost ? "sem-temperatura" : "ok";
                if (r.Reason == "driver")
                {
                    r3d.Dispose();                       // o dispositivo Direct3D morre junto com o driver
                    r3d = null;
                    backend.Recover();
                }
                return r.Reason;
            }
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
        if (!new HeatGuard(() => GpuReading.Read(nvml), required: true).CanStart())
            return "A temperatura da placa de vídeo não está sendo lida, e sem ela o teste não roda. Reinicie o notebook e tente de novo.";
        stress = new GpuStress { StopCheck = stop };
        log("Calibrando o teste...");
        stress.Calibrate();
        stress.MakeReference();
        backend = new GpuBackend(nvml, stress, log);
        log($"Limite de temperatura da GPU neste teste: {backend.TempStop} °C");
        return null;
    }

    /// <summary>A curva da CPU com a conferência da GPU (offsets e limite do Equilibrado). null = não se aplica.</summary>
    /// <param name="cp">Anota o teste da placa: se o PC travar, a próxima otimização recua.</param>
    /// <returns>A curva e como a placa se saiu: "ok", "sem-temperatura" ou "instavel". Calor só impede o modo Silencioso.</returns>
    private static (CpuCurve.Outcome? Curve, string Card) RunCurve(AsusAcpi? asus, Profile balanced, bool fast, GpuBackend backend, int core, int mem,
                                              int balCap, Action<string> log, Action<OptimizeProgress> progress, Func<bool> stop,
                                              Checkpoint cp)
    {
        if (asus is null || !Capabilities.Load().Allowed("asus_modos") || !asus.ModeSupported())
        {
            log("Curva da CPU: sem os modos da ASUS; o Equilibrado fica com o ajuste padrão da CPU.");
            return (null, "ok");
        }
        if (string.IsNullOrEmpty(balanced.SchemeGuid) || !PowerPlans.Exists(balanced.SchemeGuid))
        {
            log("Curva da CPU: o plano de energia do Equilibrado não existe; a curva foi pulada.");
            return (null, "ok");
        }
        progress(new OptimizeProgress("cpu", "Curva da CPU: esfriando e medindo nos modos Equilibrado e Silencioso..."));
        string card = "ok";
        Func<int, double?> gpuCheck = mode =>
        {
            if (card != "ok") return null;
            try
            {
                progress(new OptimizeProgress("cpu", $"Curva da CPU: placa de vídeo no modo {AsusModes.Display(mode)}..."));
                asus.SetMode(mode);
                Thread.Sleep(2000);
                Outcome o;
                cp.Begin("curva", core, mem);
                try
                {
                    backend.Apply(core, mem);
                    o = backend.Measure(balCap, fast ? 15 : 25);
                }
                finally
                {
                    cp.End();                                  // só uma trava do PC ou o programa fechado deixam a marca
                }
                if (!o.Ok && o.Reason != "temperatura") card = o.Interrupted ? o.Reason : "instavel";
                return o.Ok ? o.AluRate : null;
            }
            catch (Exception ex) when (ex is NvmlException or CudaException)
            {
                log($"  A placa de vídeo falhou no modo {AsusModes.Display(mode)}: {ex.Message}");
                if (ex is not NvmlException { NotSupported: true }) card = "instavel";     // não aceitar limite de clock não é falha
                return null;
            }
        };
        try
        {
            var cpuBackend = new RealCpuBackend(asus, balanced.SchemeGuid);
            return (CpuCurve.Sweep(cpuBackend, fast, log, p => progress(new OptimizeProgress("cpu", "", CpuPoint: p)), stop, gpuCheck), card);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log($"  A curva da CPU falhou ({ex.Message}); o Equilibrado fica como está.");
            var o = new CpuCurve.Outcome { Message = $"A curva da CPU falhou: {ex.Message}" };
            return (o, card);
        }
        finally
        {
            try { backend.Apply(0, 0); } catch (Exception) { }
        }
    }

    /// <summary>Só a curva da CPU (uns 5 min): decide o modo da ASUS do Equilibrado sem refazer o ajuste da GPU.</summary>
    public static OptimizeOutcome RunCpuCurveOnly(bool fast, AsusAcpi? asus, GpuHolder gpu, string version,
                                                  Action<string> log, Action<OptimizeProgress> progress, CancellationToken ct)
    {
        if (!TestedModel.WritesAllowed) return Blocked();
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
            var cp = new Checkpoint(Checkpoint.DefaultPath);
            if (cp.Unfinished)
                return Finish(report, outcome, "erro", "O último teste da placa de vídeo não terminou: o PC travou ou o programa foi fechado. " +
                              "Faça a otimização completa, que recua o ajuste. Nada mudou.", L);
            L($"Curva da CPU {(fast ? "rápida" : "completa")} iniciada (o ajuste da GPU não muda).");
            if (gpu.Parked && asus is not null)
            {
                progress(new OptimizeProgress("preparo", "Religando a placa de vídeo dedicada (modo Eco)..."));
                L("Religando a placa dedicada (estava no modo Eco) para conferir a GPU no modo Silencioso...");
                GpuEco.Disable(asus, gpu);
            }
            // Sem conferir a placa, o Silencioso poderia ser escolhido e esquentá-la
            if ((gpu.Get() ?? gpu.Acquire(new[] { 1, 2 })) is not Nvml nvml)
                return Finish(report, outcome, "sem-gpu", "A placa NVIDIA não respondeu, e a curva precisa conferi-la. Nada mudou.", L);
            if (PrepareGpu(nvml, fast, report, L, progress, Stop, out stress, out var backend) is string error)
                return Finish(report, outcome, "erro", error + " Nada mudou.", L);
            var (curve, card) = RunCurve(asus, balanced, fast, backend, balanced.CoreOffset, balanced.MemOffset, balanced.GpuClockCapMhz,
                                 L, progress, Stop, cp);
            if (Stop()) return Finish(report, outcome, "cancelado", "Curva da CPU cancelada: nada mudou.", L);
            if (!SavesProfiles(card))
                return Finish(report, outcome, card, card == "sem-temperatura"
                    ? "A temperatura da placa de vídeo deixou de ser lida, e o teste parou por segurança. Nada mudou."
                    : "A placa de vídeo falhou com o ajuste atual dos perfis. Nada mudou. Refaça a otimização completa.", L);
            if (curve is null) return Finish(report, outcome, "sem-suporte", "Este notebook não tem os modos da ASUS: nada mudou.", L);
            report.Data["eficiencia_cpu"] = curve.Report;
            outcome.CpuMessage = curve.Message;
            if (curve.AsusMode is not int mode)
                return Finish(report, outcome, "invalido", curve.Message, L);
            balanced.AsusMode = mode;
            var changed = new Dictionary<string, Profile> { [ProfileNames.Equilibrado] = balanced };
            cfg.SetProfiles(changed);
            cfg.Save();
            saved = changed;                                    // só depois de gravar: vai para o relatório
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
        foreach (var (dir, d) in Reports.NewestFirst(t => t is null or "otimizacao" or "curva_cpu"))
        {
            return new LastRun(dir, Reports.When((string?)d["inicio"]), (string?)d["versao"] ?? "?", (string?)d["resultado"] ?? "?", (string?)d["mensagem"] ?? "");
        }
        return null;
    }

    private static OptimizeOutcome Blocked() => new() { Result = "modelo", Message = TestedModel.BlockedText };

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

    private static (JsonObject Sweep, int? Eco, int? Bal, string Status) EfficiencySweep(GpuBackend backend, int core, int mem, int fmax, double seconds,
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
                }, null, null, "ok");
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
            }
            progress(new OptimizeProgress("eficiencia", "", null, p));
            if (!o.Ok) break;                                // os valores finais não servem: o resto não muda isso
        }
        backend.Apply(0, 0);
        string status = SweepStatus(points);
        var (eco, bal, why) = ChooseCaps(points);
        bool measured = eco > 0 || bal > 0 || points.Any(p => p.Frac == 1.0 && p.Eff is not null);     // sem o clock máximo medido, valem as regras
        log("  " + why);
        return (new JsonObject
        {
            ["pontos"] = JsonSerializer.SerializeToNode(points), ["suportado"] = true,
            ["economia_cap"] = eco, ["equilibrado_cap"] = bal, ["motivo"] = why,
        }, measured ? eco : null, measured ? bal : null, status);
    }
}
