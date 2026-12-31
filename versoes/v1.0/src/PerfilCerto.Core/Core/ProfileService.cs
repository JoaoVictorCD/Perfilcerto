using System;
using System.Collections.Generic;
using System.Diagnostics;
using PerfilCerto.Hardware;

namespace PerfilCerto.Core;

/// <summary>
/// Resolve e aplica os perfis, com as mesmas regras da versão Python:
///   - fonte "perfilcerto": os perfis medidos pela otimização;
///   - fonte "fabrica": o modo oficial da ASUS, o plano Equilibrado do Windows
///     e a GPU sem offsets nem limite (para comparar);
///   - perfil Manual: os ajustes do usuário.
/// Tudo é chamada direta à API do Windows, à BIOS e ao driver: sem abrir
/// programas. Só o modo Eco (desligar/religar a placa) leva alguns segundos.
/// </summary>
public sealed class ProfileService
{
    private readonly object _switchGate = new();

    /// <summary>O notebook está para dormir? (ver SleepGuard)</summary>
    public Func<bool> SleepSoon { get; set; } = () => false;

    /// <summary>O perfil a aplicar de novo com a tampa aberta: a placa não foi desligada ou religada porque o notebook
    /// ia dormir. null = nada ficou por terminar.</summary>
    public string? Pending { get; private set; }

    /// <summary>Outra parte do programa vai refazer a troca sozinha.</summary>
    public void ForgetPending() => Pending = null;

    public AsusAcpi? Asus { get; }
    public GpuHolder Gpu { get; }

    public ProfileService(AsusAcpi? asus, GpuHolder gpu)
    {
        Asus = asus;
        Gpu = gpu;
    }

    /// <summary>O perfil que vale para este nome, conforme a fonte escolhida.</summary>
    public static Profile? Resolve(string name, Config cfg)
    {
        if (name == ProfileNames.Manual)
            return cfg.Manual;
        if (cfg.Source == Config.SourceFactory)
            return FactoryProfile(name);
        return cfg.Profiles.TryGetValue(name, out var p) ? p : null;
    }

    /// <summary>Por que não há o que aplicar neste nome; null = há.</summary>
    public static string? WhyMissing(string name, Config cfg) =>
        cfg.Unread ? "Não deu para ler o config.json agora, onde ficam os perfis. Feche outros programas que usem o arquivo e tente de novo."
        : Resolve(name, cfg) is not null ? null
        : name == ProfileNames.Manual ? "O perfil Manual ainda não foi configurado."
        : "Ainda não há perfis. Rode a otimização (aba Otimizar) ou use os perfis de fábrica.";

    public static Profile FactoryProfile(string name) => new()
    {
        Name = name,
        BoostMode = 2,
        Epp = 50,
        Sched = 5,
        AsusMode = ProfileNames.FactoryAsusMode(name),
        SchemeGuid = PowerPlans.Balanced.ToString(),
    };

    public bool Switching { get; private set; }

    /// <summary>Roda algo que mexe no hardware sem nenhuma troca de perfil no meio
    /// (o diagnóstico): uma troca pedida enquanto isso espera terminar.</summary>
    public T Exclusive<T>(Func<T> work)
    {
        lock (_switchGate) return work();
    }

    /// <summary>Aplica um perfil. Uma troca de cada vez (janela e bandeja).</summary>
    public SwitchResult Apply(string name, bool allowEco = true)
    {
        var now = Config.Load();
        if (now.Unread) return SwitchResult.NotApplied(name, WhyMissing(name, now)!);
        string source = now.Source;
        if (!TestedModel.CanApply(name, source)) return SwitchResult.NotApplied(name, TestedModel.BlockedText);
        if (!TestedModel.WritesAllowed) return ApplyFactoryOnly(name);
        lock (_switchGate)
        {
            Switching = true;
            var sw = Stopwatch.StartNew();
            var warnings = new List<string>();
            bool applied = false;
            try
            {
                var cfg = Config.Load();
                Log.Info($"Trocando para {name} (fonte {cfg.Source})");
                var prof = Resolve(name, cfg);
                if (prof is null || cfg.Unread) return SwitchResult.NotApplied(name, WhyMissing(name, cfg)!);
                var caps = Capabilities.Load();
                bool wantEco = allowEco && name == ProfileNames.Economia && cfg.Source == Config.SourcePerfilCerto
                               && cfg.EcoGpuInEconomy && Asus is not null && caps.Allowed("asus_eco_gpu");
                bool ecoNow = GpuEco.IsOn(Asus);
                if (ecoNow && !wantEco && SleepSoon())
                {
                    Log.Info($"{name} adiado: o notebook está para dormir, e a placa seria religada no meio");
                    Pending = name;
                    return SwitchResult.WaitForLid(name);
                }
                Pending = null;

                if (ecoNow && !wantEco)
                {
                    using (Log.Timed("Religar a placa dedicada (modo Eco)"))
                        if (!GpuEco.Disable(Asus!, Gpu))
                            warnings.Add(Gpu.Hung ? StuckGpu.HungText : "A placa de vídeo dedicada foi religada, mas ainda não respondeu; " +
                                         "os ajustes dela ficam para depois. Veja o aviso na aba Monitor.");
                }
                if (wantEco && !ecoNow)
                {
                    string? stuck = Gpu.Hung ? StuckGpu.HungText : GpuEco.FailedInWindows() ? StuckGpu.FailedText : null;
                    var (ok, why) = stuck is not null ? (false, stuck) : GpuEco.CanEnable(Asus, Gpu.Get());
                    if (ok)
                    {
                        using (Log.Timed("Aplicar CPU e modo da ASUS"))
                            warnings.AddRange(ApplyProfile(prof, null, caps, cfg, skipGpu: true));
                        using (Log.Timed("Desligar a placa dedicada (modo Eco)"))
                        {
                            var (eco, msg) = GpuEco.Enable(Asus!, Gpu, SleepSoon);
                            if (eco == EcoResult.Postponed)
                            {
                                Pending = name;
                                Log.Info("Modo Eco adiado: o notebook está para dormir. Termina com a tampa aberta");
                            }
                            else if (eco == EcoResult.Refused)
                            {
                                warnings.Add(msg);
                                warnings.AddRange(ApplyProfile(prof, Gpu.Get(), caps, cfg, skipAsus: true));
                            }
                            else if (!GpuEco.LeftWindows()) warnings.Add(StuckGpu.StillThereText);
                        }
                    }
                    else
                    {
                        warnings.Add(stuck ?? $"A placa de vídeo dedicada continua ligada: {why}");
                        warnings.AddRange(ApplyProfile(prof, Gpu.Get(), caps, cfg));
                    }
                }
                else if (wantEco && ecoNow)
                {
                    warnings.AddRange(ApplyProfile(prof, null, caps, cfg, skipGpu: true));
                }
                else
                {
                    using (Log.Timed("Aplicar CPU, modo da ASUS e GPU"))
                        warnings.AddRange(ApplyProfile(prof, Gpu.Get(), caps, cfg));
                }
                cfg = Config.Load();            // ApplyProfile pode ter gravado marcas
                applied = true;                 // daqui em diante só falta gravar a escolha
                cfg.ActiveProfile = name;
                if (cfg.TrySave() is string problem) warnings.Add(SwitchResult.NotSaved(problem));
            }
            catch (Exception ex)
            {
                Log.Error($"Erro ao aplicar {name}", ex);
                warnings.Add($"Erro ao aplicar o perfil; parte dos ajustes pode ter mudado ({ex.Message}).");
            }
            finally
            {
                Switching = false;
            }
            Log.Info($"Troca para {name}: {sw.Elapsed.TotalSeconds:0.00} s");
            foreach (var w in warnings) Log.Info($"  aviso: {w}");
            return new SwitchResult(name, Math.Round(sw.Elapsed.TotalSeconds, 1), warnings, applied);
        }
    }

    /// <summary>Botão "Reiniciar placa" do Monitor: recupera a placa que não responde e reaplica o perfil ativo.</summary>
    public bool RestartGpu()
    {
        if (!TestedModel.WritesAllowed) return false;
        lock (_switchGate)
        {
            if (Gpu.Hung) return false;
            if (Gpu.FailingFor is null) return true;     // voltou sozinha (ou foi desligada) enquanto esperava
            Switching = true;
            try
            {
                if (!GpuEco.Recover(Gpu)) return false;
            }
            finally { Switching = false; }
            if (Config.Load().ActiveProfile is string active) Apply(active, allowEco: false);
            return true;
        }
    }

    /// <summary>
    /// Num ASUS que não é o modelo testado: só o perfil de fábrica (plano Equilibrado do Windows e modo
    /// da ASUS). Não mexe no modo Eco, nas ventoinhas nem na placa de vídeo.
    /// </summary>
    private SwitchResult ApplyFactoryOnly(string name)
    {
        lock (_switchGate)
        {
            Switching = true;
            var sw = Stopwatch.StartNew();
            var warnings = new List<string>();
            bool applied = false;
            try
            {
                var cfg = Config.Load();
                Log.Info($"Trocando para {name} (fábrica, ASUS não testado)");
                var prof = FactoryProfile(name);
                if (!PowerPlans.Activate(prof.SchemeGuid)) warnings.Add("O Windows não ativou o plano Equilibrado.");
                if (Asus is not null && prof.AsusMode is int mode)
                {
                    try
                    {
                        if (!Asus.SetMode(mode)) warnings.Add("A BIOS da ASUS recusou a troca de modo (este modelo pode não ter esse comando).");
                    }
                    catch (Exception ex) { warnings.Add($"Não foi possível trocar o modo da ASUS ({ex.Message})."); }
                }
                cfg = Config.Load();
                applied = true;                 // daqui em diante só falta gravar a escolha
                cfg.ActiveProfile = name;
                if (cfg.TrySave() is string problem) warnings.Add(SwitchResult.NotSaved(problem));
            }
            catch (Exception ex)
            {
                Log.Error($"Erro ao aplicar {name}", ex);
                warnings.Add($"Erro ao aplicar o perfil; parte dos ajustes pode ter mudado ({ex.Message}).");
            }
            finally
            {
                Switching = false;
            }
            Log.Info($"Troca para {name}: {sw.Elapsed.TotalSeconds:0.00} s");
            foreach (var w in warnings) Log.Info($"  aviso: {w}");
            return new SwitchResult(name, Math.Round(sw.Elapsed.TotalSeconds, 1), warnings, applied);
        }
    }

    /// <summary>
    /// Grava de novo as curvas de ventoinha do perfil ativo (sem trocar de modo). A BIOS pode voltar
    /// às de fábrica ao acordar ou ao ligar/desligar a tomada.
    /// </summary>
    public void ReapplyFans(string reason)
    {
        if (!TestedModel.WritesAllowed) return;
        lock (_switchGate)
        {
            try
            {
                var cfg = Config.Load();
                if (Asus is null || cfg.ActiveProfile is not string name || !cfg.GetBool("curva_ventoinha_aplicada")) return;
                var prof = Resolve(name, cfg);
                var factory = cfg.FactoryCurves;
                if (prof is null || factory is null) return;
                foreach (var (fan, curve) in new[] { ("cpu", prof.FanCpu), ("gpu", prof.FanGpu) })
                {
                    if (curve is null) continue;
                    var (pts, _) = Fans.Validate(curve, Fans.FloorFor(factory, fan));
                    SetFanLogged(fan, pts);
                }
                Log.Info($"Curvas de ventoinha de {name} gravadas de novo ({reason})");
            }
            catch (Exception ex)
            {
                Log.Error("Erro ao regravar as curvas de ventoinha", ex);
            }
        }
    }

    private void SetFanLogged(string fan, List<int[]> pts)
    {
        if (!Asus!.SetFanCurve(fan, pts)) Log.Info($"  aviso: a BIOS recusou a curva da ventoinha da {fan.ToUpperInvariant()}");
    }

    /// <summary>Plano de energia, modo da ASUS (com as curvas de ventoinha) e GPU.</summary>
    private List<string> ApplyProfile(Profile prof, Nvml? nvml, Capabilities caps, Config cfg,
                                      bool skipGpu = false, bool skipAsus = false)
    {
        var warnings = new List<string>();
        if (!string.IsNullOrEmpty(prof.SchemeGuid) && caps.Allowed("perfis_cpu") && !PowerPlans.Activate(prof.SchemeGuid))
            warnings.Add("O Windows não ativou o plano de energia do perfil (ele foi apagado?). Rode a otimização de novo.");
        if (!skipAsus && Asus is not null && prof.AsusMode is int mode && caps.Allowed("asus_modos"))
            warnings.AddRange(ApplyAsus(prof, mode, cfg));
        if (skipGpu) return warnings;
        if (nvml is null)
        {
            warnings.Add("GPU NVIDIA não disponível: a placa de vídeo não foi ajustada.");
            return warnings;
        }
        try
        {
            nvml.SetOffset(Nvml.ClockGraphics, prof.CoreOffset);
            nvml.SetOffset(Nvml.ClockMem, prof.MemOffset);
        }
        catch (NvmlException ex) { warnings.Add($"Não foi possível ajustar o offset da GPU ({ex.Message})."); }
        if (prof.GpuClockCapMhz > 0 && caps.Allowed("limite_clock_gpu"))
        {
            try { nvml.LockMaxClock(prof.GpuClockCapMhz); }
            catch (NvmlException ex) { warnings.Add($"Não foi possível limitar o clock da GPU ({ex.Message})."); }
        }
        else
        {
            nvml.ResetLockedClock();
        }
        return warnings;
    }

    /// <summary>Troca o modo da ASUS. Se uma curva de ventoinha do Manual foi gravada
    /// antes, grava de volta a curva de fábrica do novo modo.</summary>
    private List<string> ApplyAsus(Profile prof, int mode, Config cfg)
    {
        var warnings = new List<string>();
        var asus = Asus!;
        try
        {
            bool ok;
            if (cfg.GetBool("limite_cpu_aplicado"))
            {
                ok = asus.ResetPowerLimits(mode);     // limpa o que a v0.4.1 gravou
                cfg.SetBool("limite_cpu_aplicado", false);
                cfg.Save();
            }
            else ok = asus.SetMode(mode);
            if (!ok) warnings.Add("A BIOS da ASUS recusou a troca de modo.");
        }
        catch (Exception ex)
        {
            warnings.Add($"Não foi possível trocar o modo da ASUS ({ex.Message}).");
            return warnings;
        }

        bool wantsFans = prof.FanCpu is not null || prof.FanGpu is not null;
        var factory = Fans.FactoryCurves(asus, cfg);
        if (factory is not null && cfg.FactoryCurves is null)
        {
            cfg.FactoryCurves = factory;
            cfg.Save();
        }
        try
        {
            if (cfg.GetBool("curva_ventoinha_aplicada") && factory is not null && factory.TryGetValue(mode, out var fac))
                foreach (var fan in Fans.Names)
                    asus.SetFanCurve(fan, fac[fan]);
            bool wrote = false;
            if (wantsFans)
            {
                if (factory is null)
                    warnings.Add("Não foi possível ler as curvas de fábrica: as curvas de ventoinha do Manual não foram aplicadas.");
                else
                {
                    foreach (var (fan, curve) in new[] { ("cpu", prof.FanCpu), ("gpu", prof.FanGpu) })
                    {
                        if (curve is null) continue;
                        var (pts, _) = Fans.Validate(curve, Fans.FloorFor(factory, fan));
                        if (asus.SetFanCurve(fan, pts)) wrote = true;
                        else warnings.Add($"A BIOS recusou a curva da ventoinha da {fan.ToUpperInvariant()}.");
                    }
                }
            }
            if (wrote != cfg.GetBool("curva_ventoinha_aplicada"))
            {
                cfg.SetBool("curva_ventoinha_aplicada", wrote);
                cfg.Save();
            }
        }
        catch (Exception ex) { warnings.Add($"Não foi possível ajustar as ventoinhas ({ex.Message})."); }
        return warnings;
    }
}
