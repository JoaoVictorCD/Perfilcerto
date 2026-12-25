using System;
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
    private readonly ManualResetEvent _stopShowing = new(false);
    private AsusAcpi? _asus;
    private GpuHolder? _gpu;

    public ProfileService Profiles { get; private set; } = null!;
    public SensorMonitor Sensors { get; private set; } = null!;
    public TrayIcon Tray { get; private set; } = null!;
    public MainWindow? Window { get; private set; }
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
        Appearance.Load().Apply(Resources);          // visual escolhido em Personalização, antes da janela abrir
        DispatcherUnhandledException += (_, ev) =>
        {
            ev.Handled = true;                     // registra e segue: um erro na tela não derruba o programa
            if (Appearance.IsFontFailure(ev.Exception) && Appearance.UseFallbackFonts(Resources))
            {
                Log.Info($"O Windows não abriu uma fonte ({ev.Exception.Message}); a janela passou a usar Arial e Courier New");
                return;
            }
            Log.Error("Erro não tratado na janela", ev.Exception);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ev) =>
        {
            Log.Error("Erro fatal", ev.ExceptionObject as Exception);
            Log.Flush();
        };
        TaskScheduler.UnobservedTaskException += (_, ev) =>
        {
            Log.Error("Erro numa tarefa em segundo plano", ev.Exception);
            ev.SetObserved();
        };

        bool trayOnly = e.Args.Contains("--bandeja");
        if (!AcquireSingleInstance())
        {
            Shutdown();
            return;
        }
        // Com administrador, passa a vez para uma janela sem; sem, conecta ao agente (ou volta ao jeito de antes).
        if (Elevation.IsAdmin)
        {
            if (!e.Args.Contains("--admin") && HandOffToNormalWindow())
            {
                Shutdown();
                return;
            }
        }
        else if (!ConnectAgent())
        {
            if (RelaunchAsAdmin())
            {
                Shutdown();
                return;
            }
            Log.Info("Sem administrador e sem o agente: ajustes de hardware indisponíveis");
        }
        _showEvent = CreateShowEvent();
        if (_showEvent is not null)
            new Thread(() =>
            {
                while (WaitHandle.WaitAny([_showEvent, _stopShowing]) == 0)
                    Dispatcher.BeginInvoke(new Action(ShowMainWindow));
            }) { IsBackground = true, Name = "mostrar-janela" }.Start();

        Updater.CleanupOld();
        Log.Info($"PerfilCerto {Version} (C#) iniciado{(trayOnly ? " na bandeja" : "")}"
                 + (Elevation.IsAdmin ? " como administrador" : _agent is not null ? " sem administrador, com o agente" : "")
                 + (e.Args.Contains("--atualizado") ? " (acabou de ser atualizado)" : ""));
        _asus = AsusAcpi.TryOpen();
        _gpu = new GpuHolder { Parked = GpuEco.IsOn(_asus) };
        Profiles = new ProfileService(_asus, _gpu);
        Sensors = new SensorMonitor(_asus, _gpu);
        StartStatusFeed();                              // outros programas (MacShell) leem daqui em vez de medir de novo
        MacShellHost.StartWhenFree(Environment.ProcessPath, Config.Load().MacShell);    // a aparência do Mac, se ligada
        Tray = new TrayIcon(this);
        if (!trayOnly)
            ShowMainWindow();

        // Limite de carga: reiniciar cancela a "carga completa uma vez" (como no G-Helper) e reaplica o limite.
        var cfgBattery = Config.Load();
        if (cfgBattery.ChargeFullOnce)
        {
            cfgBattery.ChargeFullOnce = false;
            if (cfgBattery.TrySave() is string problem) Tray.Notify("Configuração não gravada", problem);
        }
        _ = Task.Run(Reports.WarmIndex);                    // as abas acham o último relatório sem ler todos
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
        Microsoft.Win32.SystemEvents.SessionEnding += OnSessionEnding;
        var batteryTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        batteryTimer.Tick += (_, _) =>
        {
            if (Battery.CheckFullOnce(_asus))
                Tray.Notify("Bateria cheia", Battery.LimitProblem is string problem
                    ? $"A carga completa terminou, mas o limite de carga pode não ter voltado. {problem}"
                    : "A carga completa terminou; o limite de carga voltou.");
            Window?.RefreshBattery();
        };
        batteryTimer.Start();

        // Limite de carga, curvas e último perfil: chamadas à BIOS e arquivos, fora da thread da janela
        // (a janela ficava ~1 s parada ao abrir).
        _ = StartupHardware();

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

    /// <summary>O aviso "mostre a janela" para uma segunda abertura. A cópia com administrador que acabou de
    /// passar a vez pode ainda segurar o nome por um instante: tenta por alguns segundos.</summary>
    private static EventWaitHandle? CreateShowEvent()
    {
        for (int i = 0; i < 20; i++)
        {
            try { return new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName); }
            catch (UnauthorizedAccessException) { Thread.Sleep(250); }
        }
        Log.Info("O aviso de 'mostrar a janela' não foi criado; abrir de novo não vai trazer esta janela");
        return null;
    }

    /// <summary>
    /// O que a abertura faz no hardware, em segundo plano: limite de carga, curvas do Equilibrado nos
    /// perfis gravados (uma vez) e o último perfil (o driver da NVIDIA zera os offsets ao reiniciar).
    /// </summary>
    private async Task StartupHardware()
    {
        string? active = await Task.Run(() =>
        {
            if (TestedModel.Level == Access.AsusBasics && Config.Load() is var c && c.Source != Config.SourceFactory)
            {
                c.Source = Config.SourceFactory;                 // só os perfis de fábrica valem aqui
                if (c.TrySave() is string problem)               // avisa e segue: o limite de carga não depende disto
                    Dispatcher.BeginInvoke(new Action(() => Tray.Notify("Configuração não gravada", problem)));
            }
            Battery.Apply(_asus, "ao abrir");
            try
            {
                if (Fans.AddBalancedCurves(Config.Load())) Log.Info("Curvas de ventoinha próprias adicionadas ao Equilibrado");
            }
            catch (Exception ex) { Log.Error("Erro ao adicionar as curvas do Equilibrado", ex); }
            var last = Config.Load();
            if (last.Unread)
                Dispatcher.BeginInvoke(new Action(() => Tray.Notify("Configuração não lida",
                    "O limite de carga e o último perfil podem não ter sido aplicados: o config.json está preso por outro programa. " +
                    "Feche-o e abra o PerfilCerto de novo.")));
            return last.ActiveProfile;
        });
        Window?.RefreshBattery();
        Window?.RefreshProfiles();
        if (active is not null) await SwitchProfile(active);
    }

    // A BIOS pode esquecer o limite de carga: reaplica ao acordar, ao mudar a fonte de energia e ao desligar.
    // O Windows avisa a mesma troca duas ou três vezes seguidas: só a última, 2 s depois, reaplica.
    private CancellationTokenSource? _powerPending;

    private void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Suspend) return;
        string reason = e.Mode == Microsoft.Win32.PowerModes.Resume ? "ao acordar" : "tomada ligada ou desligada";
        var pending = new CancellationTokenSource();
        Interlocked.Exchange(ref _powerPending, pending)?.Cancel();
        Task.Run(async () =>
        {
            try { await Task.Delay(TimeSpan.FromSeconds(2), pending.Token); }
            catch (OperationCanceledException) { return; }
            Battery.Apply(_asus, reason);
            _ = Dispatcher.BeginInvoke(new Action(() => Window?.RefreshBattery()));     // a BIOS pode ter recusado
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
        Log.Flush();
        base.OnExit(e);
    }

    /// <summary>Algo que mexe no hardware ou reabre o programa está rodando: só uma coisa dessas por vez.</summary>
    public bool TestRunning => Optimizing || Diagnosing || Benchmarking || Updating;

    /// <summary>Troca de perfil em segundo plano; a janela e o ícone acompanham.</summary>
    public Task<SwitchResult> SwitchProfile(string name)
    {
        if (Optimizing || Benchmarking)
        {
            string wait = Optimizing
                ? "A otimização da GPU está rodando: o perfil não foi trocado. Espere terminar ou cancele na aba Otimizar."
                : "A pontuação 3D está trocando os perfis: espere terminar ou cancele na aba Pontuação.";
            Tray.Notify("Teste em andamento", wait);
            return Task.FromResult(SwitchResult.NotApplied(name, wait));
        }
        return SwitchProfileCore(name);
    }

    private Task<SwitchResult> SwitchProfileCore(string name)
    {
        Window?.OnSwitchStarted(name);
        Tray.Refresh(switching: true);
        _switchingTo = name;
        return Task.Run(() =>
        {
            PublishStatus();
            var r = Profiles.Apply(name);
            _switchingTo = null;
            PublishStatus();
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
        if (source != Config.SourceFactory && !TestedModel.WritesAllowed) return;
        var cfg = Config.Load();
        cfg.Source = source;
        if (cfg.TrySave() is string problem)
        {
            Tray.Refresh();
            Window?.OnSourceNotSaved(problem);
            Tray.Notify("Configuração não gravada", problem);
            return;
        }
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
        try
        {
            Window ??= new MainWindow(this);
        }
        catch (Exception ex)            // a janela não montou: o programa segue na bandeja (dá para atualizar por lá)
        {
            Log.Error("A janela não abriu", ex);
            Window = null;
            MessageBox.Show($"A janela do PerfilCerto não abriu ({ex.GetType().Name}: {ex.Message}).\n\n" +
                            "Ele continua no ícone perto do relógio: pelo menu dele dá para trocar de perfil e instalar uma " +
                            "versão nova quando houver. O erro ficou no perfilcerto.log.", "PerfilCerto",
                            MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        Window.Show();
        if (Window.WindowState == WindowState.Minimized)
            Window.WindowState = WindowState.Normal;
        Window.Activate();
    }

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
        StopStatusFeed();
        _agent?.Quit();                    // nada com administrador fica rodando depois de "Sair"
        _agent?.Dispose();
        _mutex?.ReleaseMutex();
        _mutex?.Dispose();
        Shutdown();
    }
}
