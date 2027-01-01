using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PerfilCerto.Core;

namespace PerfilCerto.App;

/// <summary>Diagnóstico, otimização, pontuação 3D e teste de estresse: um de cada vez, fora da thread da janela.</summary>
public partial class App
{
    public bool Diagnosing { get; private set; }

    /// <summary>Diagnóstico em segundo plano. onCheck chega na thread da janela.</summary>
    public async Task<DiagnosticReport?> RunDiagnostic(Action<Check> onCheck)
    {
        if (TestRunning) return null;
        Diagnosing = true;
        try
        {
            return await Task.Run(() => Profiles.Exclusive(() =>
                new Diagnostics(_asus, _gpu!, Version).Run(c => Dispatcher.BeginInvoke(new Action(() => onCheck(c))))));
        }
        finally
        {
            Diagnosing = false;
        }
    }

    // -- otimização ---------------------------------------------------------------
    public bool Optimizing { get; private set; }
    private CancellationTokenSource? _optCts;
    private Task<OptimizeOutcome>? _optTask;

    /// <summary>Otimização da GPU numa thread própria (20 a 60 min). Os avisos chegam na thread da janela.</summary>
    public async Task<(OptimizeOutcome Outcome, SwitchResult? Switch)?> RunOptimization(bool fast, Action<string> onLog, Action<OptimizeProgress> onProgress,
                                                         bool cpuCurveOnly = false)
    {
        if (TestRunning || Profiles.Switching) return null;
        Optimizing = true;
        _optCts = new CancellationTokenSource();
        var token = _optCts.Token;
        string? before = Config.Load().ActiveProfile;
        OptimizeOutcome result;
        try
        {
            Action<string> log = m => Dispatcher.BeginInvoke(new Action(() => onLog(m)));
            Action<OptimizeProgress> progress = p => Dispatcher.BeginInvoke(new Action(() => onProgress(p)));
            _optTask = Task.Factory.StartNew(() => Profiles.Exclusive(() => cpuCurveOnly
                    ? Optimizer.RunCpuCurveOnly(fast, _asus, _gpu!, Version, log, progress, token)
                    : Optimizer.Run(fast, _asus, _gpu!, Version, log, progress, token)),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            result = await _optTask;
        }
        finally
        {
            Optimizing = false;
        }
        Log.Info($"Otimização: {result.Result}. {result.Message}");
        // Perfis novos: ativa o Equilibrado. Senão: volta o perfil de antes (o teste deixou a GPU no padrão e a ASUS no Turbo).
        string? apply = result.ProfilesSaved ? result.ApplyProfile : before;
        var switched = apply is null ? null : await SwitchProfile(apply);
        if (Window is null || !Window.IsVisible)
            Tray.Notify("Otimização terminada", result.Message);
        return (result, switched);
    }

    public void CancelOptimization() => _optCts?.Cancel();

    // -- pontuação 3D ---------------------------------------------------------------
    public bool Benchmarking { get; private set; }
    private CancellationTokenSource? _benchCts;

    /// <summary>Como foi a volta ao perfil de antes na última pontuação; null = ela nem trocou de perfil.</summary>
    public BenchRestore? BenchRestore { get; private set; }

    /// <summary>
    /// Pontuação 3D: troca os perfis na ordem de BenchScore.Plan (alternada, e na completa ida e
    /// volta) e mede cada um. onUpdate recebe a tabela já com as passadas juntas. No fim, o perfil
    /// de antes volta.
    /// </summary>
    public async Task<string?> RunBenchmark(bool fast, bool withFactory, Action<string> status, Action<List<BenchResult>> onUpdate,
                                            Action<byte[]> preview)
    {
        BenchRestore = null;
        if (TestedModel.BenchCurrentOnly) return await RunCurrentBenchmark(fast, status, onUpdate, preview);
        if (TestRunning || Profiles.Switching || !TestedModel.WritesAllowed) return null;
        var cfg = Config.Load();
        cfg.EnsureRead();                                      // sem saber o perfil de antes, não haveria como voltar a ele
        Benchmarking = true;
        _benchCts = new CancellationTokenSource();
        var token = _benchCts.Token;
        string? beforeProfile = cfg.ActiveProfile;
        string beforeSource = cfg.Source;
        var times = fast ? BenchTimes.Fast : BenchTimes.Full;
        var plan = BenchScore.Plan(ProfileNames.Main, cfg.HasProfiles, withFactory || !cfg.HasProfiles, times.Passes);
        var runs = new List<(string Key, BenchResult Result)>();
        var order = plan.Select(p => p.Source + "/" + p.Profile).Distinct().ToList();
        List<BenchResult> Table() => order.Where(k => runs.Any(r => r.Key == k))
            .Select(k => BenchScore.Combine(runs.Where(r => r.Key == k).Select(r => r.Result).ToList())).ToList();
        var started = DateTime.Now;
        Log.Info($"Pontuação 3D iniciada ({plan.Count} medições, {times.Passes} passada(s))");
        try
        {
            for (int i = 0; i < plan.Count && !token.IsCancellationRequested; i++)
            {
                var (source, profile) = plan[i];
                string label = ProfileNames.Label(profile, source);
                string step = $"[{i + 1}/{plan.Count}] {label}";
                status($"{step}: aplicando o perfil...");
                var c = Config.Load();
                c.Source = source;
                c.Save();
                await SwitchProfileCore(profile);
                if (await MeasureOnce(profile, source, step, times, status, preview, token) is not BenchResult r) break;
                runs.Add((source + "/" + profile, r));
                onUpdate(Table());
            }
        }
        finally
        {
            Benchmarking = false;
            var c = Config.Load();
            c.Source = beforeSource;
            string? problem = c.TrySave();
            var warnings = beforeProfile is null ? new List<string>() : (await SwitchProfileCore(beforeProfile)).Warnings;
            var now = Config.Load();                           // confere no arquivo se voltou mesmo
            BenchRestore = BenchRestore.From(beforeSource, beforeProfile, now.Source, now.ActiveProfile, problem, warnings);
        }
        var table = Table();
        return table.Count > 0 ? BenchReport.Save(Version, started, fast, table) : null;
    }

    /// <summary>Espera esfriar e mede uma vez, sem trocar de perfil. null = cancelado.</summary>
    private async Task<BenchResult?> MeasureOnce(string profile, string source, string step, BenchTimes times, Action<string> status,
                                                 Action<byte[]> preview, CancellationToken token)
    {
        (int? Gpu, int? Cpu) start;
        try { start = await Benchmark3D.CoolDown(_asus, _gpu!, times, t => status($"{step}: {t}..."), token); }
        catch (TaskCanceledException) { return null; }
        var r = await Task.Factory.StartNew(() => Benchmark3D.Measure(_asus, _gpu!, times, () => token.IsCancellationRequested,
                phase => Dispatcher.BeginInvoke(new Action(() => status($"{step}: {phase}..."))),
                bytes => Dispatcher.BeginInvoke(new Action(() => preview(bytes))), TestedModel.HeatRequired),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        if (token.IsCancellationRequested) return null;
        r.Profile = profile;
        r.Source = source;
        r.Label = ProfileNames.Label(profile, source);
        r.StartGpuC = start.Gpu;
        r.StartCpuC = start.Cpu;
        Log.Info($"Pontuação 3D: {r.Label} {r.Score} pontos (GT1 {r.Gt1Fps:0}, GT2 {r.Gt2Fps:0} FPS, CPU {r.CpuScore}), " +
                 $"{r.TotalW:0} W, começou com GPU {start.Gpu?.ToString() ?? "-"} °C e CPU {start.Cpu?.ToString() ?? "-"} °C, " +
                 $"máx. GPU {r.GpuTemp?.ToString() ?? "-"} °C (para em {r.GpuStopC?.ToString() ?? "-"}){(r.Ok ? "" : ", " + r.Reason)}");
        return r;
    }

    /// <summary>Dá para ler a temperatura da placa? Onde ela é exigida (TestedModel.HeatRequired), sem isso nenhum teste de carga começa.</summary>
    public Task<bool> GpuHeatReadable() => Task.Run(() => _gpu?.Get()?.Temperature() is not null);

    /// <summary>PC de mesa com placa-mãe ASUS: mede como ele está. Não lê nem grava perfil, e nada precisa voltar no fim.</summary>
    private async Task<string?> RunCurrentBenchmark(bool fast, Action<string> status, Action<List<BenchResult>> onUpdate, Action<byte[]> preview)
    {
        if (TestRunning || Profiles.Switching) return null;
        Benchmarking = true;
        _benchCts = new CancellationTokenSource();
        var token = _benchCts.Token;
        var times = fast ? BenchTimes.Fast : BenchTimes.Full;
        var runs = new List<BenchResult>();
        var started = DateTime.Now;
        BenchRestore = new BenchRestore("Nada foi mudado no computador.", Confirmed: true);
        Log.Info($"Pontuação 3D iniciada (só o perfil atual, {times.Passes} passada(s))");
        try
        {
            while (BenchScore.AnotherPass(runs, times.Passes))
            {
                string step = $"[{runs.Count + 1}/{times.Passes}] {ProfileNames.Display(ProfileNames.Current)}";
                if (await MeasureOnce(ProfileNames.Current, "", step, times, status, preview, token) is not BenchResult r) break;
                runs.Add(r);
                onUpdate(new List<BenchResult> { BenchScore.Combine(runs) });
            }
        }
        finally
        {
            Benchmarking = false;
        }
        return runs.Count > 0 ? BenchReport.Save(Version, started, fast, new List<BenchResult> { BenchScore.Combine(runs) }) : null;
    }

    /// <summary>Teste de estresse no perfil que estiver ativo (não troca de perfil).</summary>
    public async Task<(string? Folder, Stress3DResult? Result)> RunStress(Action<StressLoop> onLoop, Action<byte[]> preview)
    {
        if (TestRunning || Profiles.Switching) return (null, null);
        Benchmarking = true;
        _benchCts = new CancellationTokenSource();
        var token = _benchCts.Token;
        var cfg = Config.Load();
        string label = cfg.ActiveProfile is string p
            ? ProfileNames.Label(p, cfg.Source) : "perfil atual";
        var started = DateTime.Now;
        Log.Info($"Teste de estresse 3D iniciado ({label})");
        try
        {
            var r = await Task.Factory.StartNew(() => Benchmark3D.Stress(_gpu!, Benchmark3D.StressLoops, Benchmark3D.StressLoopSeconds,
                    () => token.IsCancellationRequested,
                    loop => Dispatcher.BeginInvoke(new Action(() => onLoop(loop))),
                    bytes => Dispatcher.BeginInvoke(new Action(() => preview(bytes))), TestedModel.HeatRequired),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            r.Label = label;
            Log.Info("Teste de estresse 3D: " + BenchScore.StressSummary(r));
            return (r.Loops.Count > 0 || !r.Ok ? BenchReport.SaveStress(Version, started, r) : null, r);
        }
        finally
        {
            Benchmarking = false;
        }
    }

    public void CancelBenchmark() => _benchCts?.Cancel();
}
