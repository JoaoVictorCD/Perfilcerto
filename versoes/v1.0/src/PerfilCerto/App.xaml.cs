using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using PerfilCerto.App.Tray;
using PerfilCerto.App.UI;
using PerfilCerto.Core;
using PerfilCerto.Hardware;

namespace PerfilCerto.App;

/// <summary>
/// Um programa só: o ícone na bandeja vive o tempo todo; a janela abre e fecha
/// por cima dele. Fechar ou minimizar a janela deixa o PerfilCerto no ícone;
/// "Sair" no menu do ícone encerra tudo.
/// </summary>
public partial class App : Application
{
    // O mesmo nome da versão Python: as duas nunca rodam juntas (brigariam pelo hardware).
    private const string MutexName = @"Local\PerfilCertoApp";
    private const string ShowEventName = @"Local\PerfilCertoMostrar";

    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private AsusAcpi? _asus;
    private GpuHolder? _gpu;

    public ProfileService Profiles { get; private set; } = null!;
    public SensorMonitor Sensors { get; private set; } = null!;
    public TrayIcon Tray { get; private set; } = null!;
    public MainWindow? Window { get; private set; }
    public bool HasAsus => _asus is not null;
    public AsusAcpi? Asus => _asus;
    public UpdateInfo? AvailableUpdate { get; private set; }
    public string UpdateStatus { get; private set; } = "Ainda não verificado.";
    private string? _notifiedVersion;
    private string? _lastCheckLog;

    public static string Version =>
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "1.0";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Appearance.Load().Apply(Resources);          // tema escolhido na aba Sobre, antes da janela abrir
        DispatcherUnhandledException += (_, ev) =>
        {
            Log.Error("Erro não tratado na janela", ev.Exception);
            ev.Handled = true;                     // registra e segue: um erro na tela não derruba o programa
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ev) =>
            Log.Error("Erro fatal", ev.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, ev) =>
        {
            Log.Error("Erro numa tarefa em segundo plano", ev.Exception);
            ev.SetObserved();
        };

        bool trayOnly = e.Args.Contains("--bandeja");
        _mutex = new Mutex(true, MutexName, out bool created);
        if (!created)
        {
            if (EventWaitHandle.TryOpenExisting(ShowEventName, out var other))
                other.Set();                       // a v1.0 já aberta mostra a janela dela
            else
                MessageBox.Show("A versão em Python do PerfilCerto está aberta (ícone perto do relógio).\n\n" +
                                "Feche-a pelo menu do ícone (Sair) e abra esta de novo.",
                                "PerfilCerto", MessageBoxButton.OK, MessageBoxImage.Information);
            _mutex.Dispose();
            _mutex = null;
            Shutdown();
            return;
        }
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        new Thread(() =>
        {
            while (_showEvent.WaitOne())
                Dispatcher.BeginInvoke(new Action(ShowMainWindow));
        }) { IsBackground = true, Name = "mostrar-janela" }.Start();

        Updater.CleanupOld();
        Log.Info($"PerfilCerto {Version} (C#) iniciado{(trayOnly ? " na bandeja" : "")}"
                 + (e.Args.Contains("--atualizado") ? " (acabou de ser atualizado)" : ""));
        _asus = AsusAcpi.TryOpen();
        _gpu = new GpuHolder { Parked = GpuEco.IsOn(_asus) };
        Profiles = new ProfileService(_asus, _gpu);
        Sensors = new SensorMonitor(_asus, _gpu);
        Tray = new TrayIcon(this);
        if (!trayOnly)
            ShowMainWindow();

        // Limite de carga: reiniciar cancela a "carga completa uma vez" (como no G-Helper) e reaplica o limite.
        var cfgBattery = Config.Load();
        if (cfgBattery.ChargeFullOnce)
        {
            cfgBattery.ChargeFullOnce = false;
            cfgBattery.Save();
        }
        Battery.Apply(_asus, "ao abrir");
        _ = Task.Run(Files.WarmReportIndex);                    // as abas acham o último relatório sem ler todos
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
        Microsoft.Win32.SystemEvents.SessionEnding += OnSessionEnding;
        var batteryTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        batteryTimer.Tick += (_, _) =>
        {
            if (Battery.CheckFullOnce(_asus))
                Tray.Notify("Bateria cheia", "A carga completa terminou; o limite de carga voltou.");
            Window?.RefreshBattery();
        };
        batteryTimer.Start();

        // Curvas de ventoinha próprias do Equilibrado nos perfis já gravados (uma vez).
        try
        {
            if (Fans.AddBalancedCurves(Config.Load())) Log.Info("Curvas de ventoinha próprias adicionadas ao Equilibrado");
        }
        catch (Exception ex) { Log.Error("Erro ao adicionar as curvas do Equilibrado", ex); }

        // O driver da NVIDIA zera os offsets ao reiniciar: reaplica o último perfil.
        string? active = Config.Load().ActiveProfile;
        if (active is not null)
            _ = SwitchProfile(active);

        // Procura atualização 20 s depois de abrir e depois a cada 6 horas (só procura; baixar é com o usuário).
        var updates = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromHours(6) };
        updates.Tick += async (_, _) => await CheckForUpdates();
        Dispatcher.BeginInvoke(new Action(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(20));
            await CheckForUpdates();
            updates.Start();
        }));
    }

    // A BIOS pode esquecer o limite de carga: reaplica ao acordar, ao mudar a fonte de energia e ao desligar.
    private void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Suspend) return;
        string reason = e.Mode == Microsoft.Win32.PowerModes.Resume ? "ao acordar" : "tomada ligada ou desligada";
        Task.Run(() => Battery.Apply(_asus, reason));
        Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(3));                  // a BIOS assenta antes
            Profiles.ReapplyFans(reason);
        });
        Dispatcher.BeginInvoke(new Action(() => Window?.RefreshBattery()));
    }

    private void OnSessionEnding(object? sender, Microsoft.Win32.SessionEndingEventArgs e) =>
        Battery.Apply(_asus, "ao desligar o Windows");

    protected override void OnExit(ExitEventArgs e)
    {
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        Microsoft.Win32.SystemEvents.SessionEnding -= OnSessionEnding;
        base.OnExit(e);
    }

    /// <summary>Consulta as Releases. Não baixa nada.</summary>
    public async Task CheckForUpdates()
    {
        try
        {
            AvailableUpdate = await Updater.CheckAsync(Version);
            UpdateStatus = AvailableUpdate is null
                ? $"Você está na versão mais nova ({Version}). Verificado às {DateTime.Now:HH:mm}."
                : $"Versão {AvailableUpdate.Version} disponível.";
            if (AvailableUpdate is not null && AvailableUpdate.Version != _notifiedVersion)
            {
                _notifiedVersion = AvailableUpdate.Version;
                Log.Info($"Atualização disponível: {AvailableUpdate.Version}");
                Tray.Notify($"Versão {AvailableUpdate.Version} disponível",
                            "Abra o PerfilCerto, aba Sobre, e clique em Atualizar.");
            }
        }
        catch (Exception ex)
        {
            UpdateStatus = ex is System.Net.Http.HttpRequestException { StatusCode: null, InnerException: not null } || ex is TaskCanceledException
                ? Updater.Explain(ex)
                : ex is System.Net.Http.HttpRequestException ? ex.Message : $"Não foi possível verificar ({ex.Message}).";
        }
        string summary = AvailableUpdate is not null ? "" : UpdateStatus.StartsWith("Você está") ? "Verificação de atualização: nenhuma versão mais nova" : $"Verificação de atualização falhou: {UpdateStatus}";
        if (summary != "" && summary != _lastCheckLog) { _lastCheckLog = summary; Log.Info(summary); }
        Window?.RefreshUpdate();
    }

    /// <summary>
    /// Baixando ou instalando uma atualização: nenhum teste começa enquanto isso (em 18/12 um
    /// diagnóstico começou durante o download e foi cortado no meio quando o programa reabriu).
    /// </summary>
    public bool Updating { get; private set; }

    /// <summary>Baixa, confere o SHA-256, troca o .exe e reabre na versão nova.</summary>
    public async Task<string?> InstallUpdate(IProgress<double> progress)
    {
        var info = AvailableUpdate;
        if (info is null) return "Nenhuma atualização disponível.";
        if (Updater.CurrentExe() is null) return "Só dá para atualizar o PerfilCerto-v1.exe publicado.";
        if (Profiles.Switching) return "Espere a troca de perfil terminar.";
        if (Optimizing || Diagnosing || Benchmarking) return "Espere a otimização, o diagnóstico ou a pontuação terminar.";
        if (Updating) return null;
        Updating = true;
        try
        {
            Log.Info($"Baixando a versão {info.Version}");
            string file = "";
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    file = await Updater.DownloadAsync(info, progress);
                    break;
                }
                catch (Exception ex) when (attempt < 3 && Updater.IsNetwork(ex))
                {
                    Log.Info($"Download falhou ({ex.Message}); tentando de novo em 10 s ({attempt} de 3)");
                    progress.Report(0);
                    await Task.Delay(TimeSpan.FromSeconds(10));
                }
            }
            string exe = Updater.Install(file);
            Log.Info($"Instalada a versão {info.Version}; reabrindo");
            Window?.CloseForReal();
            Tray.Dispose();
            _mutex?.ReleaseMutex();           // a versão nova precisa da trava de instância única
            _mutex?.Dispose();
            _mutex = null;
            Updater.StartNew(exe);
            Sensors.Dispose();
            _gpu?.Dispose();
            _asus?.Dispose();
            Shutdown();
            return null;
        }
        catch (Exception ex)
        {
            Log.Error("Atualização falhou", ex);
            return $"A atualização falhou: {Updater.Explain(ex)}";
        }
        finally
        {
            Updating = false;
        }
    }

    public bool Diagnosing { get; private set; }

    /// <summary>Diagnóstico em segundo plano. onCheck chega na thread da janela.</summary>
    public async Task<DiagnosticReport?> RunDiagnostic(Action<Check> onCheck)
    {
        if (Diagnosing || Optimizing || Benchmarking || Updating) return null;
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

    /// <summary>Troca de perfil em segundo plano; a janela e o ícone acompanham.</summary>
    public Task<SwitchResult> SwitchProfile(string name)
    {
        if (Optimizing || Benchmarking)
        {
            string wait = Optimizing
                ? "A otimização da GPU está rodando: o perfil não foi trocado. Espere terminar ou cancele na aba Otimizar."
                : "A pontuação 3D está trocando os perfis: espere terminar ou cancele na aba Pontuação.";
            Tray.Notify("Teste em andamento", wait);
            return Task.FromResult(new SwitchResult(name, 0, new System.Collections.Generic.List<string> { wait }));
        }
        return SwitchProfileCore(name);
    }

    private Task<SwitchResult> SwitchProfileCore(string name)
    {
        Window?.OnSwitchStarted(name);
        Tray.Refresh(switching: true);
        return Task.Run(() =>
        {
            var r = Profiles.Apply(name);
            Dispatcher.BeginInvoke(new Action(() =>
            {
                Tray.Refresh();
                Tray.NotifyWarnings(r);
                Window?.OnSwitched(r);
            }));
            return r;
        });
    }

    public void SetSource(string source)
    {
        var cfg = Config.Load();
        cfg.Source = source;
        cfg.Save();
        string? active = cfg.ActiveProfile;
        if (active is not null && active != ProfileNames.Manual)
            _ = SwitchProfile(active);
        else
        {
            Tray.Refresh();
            Window?.RefreshProfiles();
        }
    }

    public void ShowMainWindow()
    {
        Window ??= new MainWindow(this);
        Window.Show();
        if (Window.WindowState == WindowState.Minimized)
            Window.WindowState = WindowState.Normal;
        Window.Activate();
    }

    // -- otimização ---------------------------------------------------------------
    public bool Optimizing { get; private set; }
    private CancellationTokenSource? _optCts;
    private Task<OptimizeOutcome>? _optTask;

    /// <summary>Otimização da GPU numa thread própria (20 a 60 min). Os avisos chegam na thread da janela.</summary>
    public async Task<OptimizeOutcome?> RunOptimization(bool fast, Action<string> onLog, Action<OptimizeProgress> onProgress,
                                                         bool cpuCurveOnly = false)
    {
        if (Optimizing || Diagnosing || Benchmarking || Updating || Profiles.Switching) return null;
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
        if (apply is not null) await SwitchProfile(apply);
        if (Window is null || !Window.IsVisible)
            Tray.Notify("Otimização terminada", result.Message);
        return result;
    }

    public void CancelOptimization() => _optCts?.Cancel();

    // -- pontuação 3D ---------------------------------------------------------------
    public bool Benchmarking { get; private set; }
    private CancellationTokenSource? _benchCts;

    /// <summary>Mede o teste 3D em cada perfil (os do PerfilCerto e, se pedir, os de fábrica), um de cada vez,
    /// e volta ao perfil e à fonte de antes. Devolve a pasta do relatório.</summary>
    /// <summary>
    /// Pontuação 3D: troca os perfis na ordem de Benchmark3D.Plan (alternada, e na completa ida e
    /// volta) e mede cada um. onUpdate recebe a tabela já com as passadas juntas. No fim, o perfil
    /// de antes volta.
    /// </summary>
    public async Task<string?> RunBenchmark(bool fast, bool withFactory, Action<string> status, Action<List<BenchResult>> onUpdate,
                                            Action<byte[]> preview)
    {
        if (Benchmarking || Optimizing || Diagnosing || Updating || Profiles.Switching) return null;
        Benchmarking = true;
        _benchCts = new CancellationTokenSource();
        var token = _benchCts.Token;
        var cfg = Config.Load();
        string? beforeProfile = cfg.ActiveProfile;
        string beforeSource = cfg.Source;
        var times = fast ? BenchTimes.Fast : BenchTimes.Full;
        var plan = Benchmark3D.Plan(ProfileNames.Main, cfg.HasProfiles, withFactory || !cfg.HasProfiles, times.Passes);
        var runs = new List<(string Key, BenchResult Result)>();
        var order = plan.Select(p => p.Source + "/" + p.Profile).Distinct().ToList();
        List<BenchResult> Table() => order.Where(k => runs.Any(r => r.Key == k))
            .Select(k => Benchmark3D.Combine(runs.Where(r => r.Key == k).Select(r => r.Result).ToList())).ToList();
        var started = DateTime.Now;
        Log.Info($"Pontuação 3D iniciada ({plan.Count} medições, {times.Passes} passada(s))");
        try
        {
            for (int i = 0; i < plan.Count && !token.IsCancellationRequested; i++)
            {
                var (source, profile) = plan[i];
                string label = ProfileNames.Display(profile) + (source == Config.SourceFactory ? " (fábrica)" : "");
                string step = $"[{i + 1}/{plan.Count}] {label}";
                status($"{step}: aplicando o perfil...");
                var c = Config.Load();
                c.Source = source;
                c.Save();
                await SwitchProfileCore(profile);
                (int? Gpu, int? Cpu) start;
                try { start = await Benchmark3D.CoolDown(_asus, _gpu!, times, t => status($"{step}: {t}..."), token); }
                catch (TaskCanceledException) { break; }
                var r = await Task.Factory.StartNew(() => Benchmark3D.Measure(_asus, _gpu!, times, () => token.IsCancellationRequested,
                        phase => Dispatcher.BeginInvoke(new Action(() => status($"{step}: {phase}..."))),
                        bytes => Dispatcher.BeginInvoke(new Action(() => preview(bytes)))),
                    CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                if (token.IsCancellationRequested) break;
                r.Profile = profile;
                r.Source = source;
                r.Label = label;
                r.StartGpuC = start.Gpu;
                r.StartCpuC = start.Cpu;
                runs.Add((source + "/" + profile, r));
                Log.Info($"Pontuação 3D: {label} {r.Score} pontos (GT1 {r.Gt1Fps:0}, GT2 {r.Gt2Fps:0} FPS, CPU {r.CpuScore}), " +
                         $"{r.TotalW:0} W, começou com GPU {start.Gpu?.ToString() ?? "-"} °C e CPU {start.Cpu?.ToString() ?? "-"} °C, " +
                         $"máx. GPU {r.GpuTemp?.ToString() ?? "-"} °C (para em {r.GpuStopC?.ToString() ?? "-"}){(r.Ok ? "" : ", " + r.Reason)}");
                onUpdate(Table());
            }
        }
        finally
        {
            Benchmarking = false;
            var c = Config.Load();
            c.Source = beforeSource;
            c.Save();
            if (beforeProfile is not null) await SwitchProfileCore(beforeProfile);
        }
        var table = Table();
        return table.Count > 0 ? Benchmark3D.Save(Version, started, fast, table) : null;
    }

    /// <summary>Teste de estresse no perfil que estiver ativo (não troca de perfil).</summary>
    public async Task<(string? Folder, Stress3DResult? Result)> RunStress(Action<StressLoop> onLoop, Action<byte[]> preview)
    {
        if (Benchmarking || Optimizing || Diagnosing || Updating || Profiles.Switching) return (null, null);
        Benchmarking = true;
        _benchCts = new CancellationTokenSource();
        var token = _benchCts.Token;
        var cfg = Config.Load();
        string label = cfg.ActiveProfile is string p
            ? ProfileNames.Display(p) + (cfg.Source == Config.SourceFactory ? " (fábrica)" : "") : "perfil atual";
        var started = DateTime.Now;
        Log.Info($"Teste de estresse 3D iniciado ({label})");
        try
        {
            var r = await Task.Factory.StartNew(() => Benchmark3D.Stress(_asus, _gpu!, Benchmark3D.StressLoops, Benchmark3D.StressLoopSeconds,
                    () => token.IsCancellationRequested,
                    loop => Dispatcher.BeginInvoke(new Action(() => onLoop(loop))),
                    bytes => Dispatcher.BeginInvoke(new Action(() => preview(bytes)))),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            r.Label = label;
            Log.Info("Teste de estresse 3D: " + Benchmark3D.StressSummary(r));
            return (r.Loops.Count > 0 || !r.Ok ? Benchmark3D.SaveStress(Version, started, r) : null, r);
        }
        finally
        {
            Benchmarking = false;
        }
    }

    public void CancelBenchmark() => _benchCts?.Cancel();

    public void ExitApp()
    {
        Log.Info("Encerrando: 'Sair' no menu do ícone");
        if (_optTask is { IsCompleted: false })
        {
            // Nunca sair com um offset de teste aplicado: cancela e espera a GPU voltar ao padrão.
            _optCts?.Cancel();
            _optTask.Wait(TimeSpan.FromSeconds(30));
        }
        Window?.CloseForReal();
        Tray.Dispose();
        Sensors.Dispose();
        _gpu?.Dispose();
        _asus?.Dispose();
        _mutex?.ReleaseMutex();
        _mutex?.Dispose();
        Shutdown();
    }
}
