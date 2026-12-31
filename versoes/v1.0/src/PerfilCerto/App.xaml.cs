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
    private Thread? _showThread;
    private volatile bool _showPending;             // pediram a janela pelo atalho e ela ainda não abriu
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
        var handover = TrayReturn.Parse(e.Args);        // só com o ícone, no lugar de uma cópia que fechou a janela
        if (!(handover is null ? AcquireSingleInstance() : TakeOver()))
        {
            Shutdown();
            return;
        }
        // Com administrador, passa a vez para uma janela sem; sem, conecta ao agente (ou volta ao jeito de antes).
        // No lugar de outra cópia, o agente já está conectado (TakeOver).
        if (Elevation.IsAdmin)
        {
            if (!e.Args.Contains("--admin") && HandOffToNormalWindow())
            {
                Shutdown();
                return;
            }
        }
        else if (_agent is null && !ConnectAgent())
        {
            if (RelaunchAsAdmin())
            {
                Shutdown();
                return;
            }
            Log.Info("Sem administrador e sem o agente: ajustes de hardware indisponíveis");
        }
        _showEvent ??= CreateShowEvent();
        if (_showEvent is not null)
        {
            _showThread = new Thread(() =>
            {
                while (WaitHandle.WaitAny([_showEvent, _stopShowing]) == 0)
                {
                    _showPending = true;
                    Dispatcher.BeginInvoke(new Action(ShowMainWindow));
                }
            }) { IsBackground = true, Name = "mostrar-janela" };
            _showThread.Start();
        }

        Updater.CleanupOld();
        Log.Info($"PerfilCerto {Version} (C#) iniciado{(trayOnly ? " na bandeja" : "")}"
                 + (Elevation.IsAdmin ? " como administrador" : _agent is not null ? " sem administrador, com o agente" : "")
                 + (e.Args.Contains("--atualizado") ? " (acabou de ser atualizado)" : "")
                 + (handover is not null ? " (no lugar da cópia que tinha a janela)" : ""));
        _asus = AsusAcpi.TryOpen();
        _gpu = new GpuHolder(hung: StuckGpu.StillGivenUp(Config.Load().GpuGaveUpAt, StuckGpu.BootedAt(), DateTime.UtcNow))
        {
            Parked = GpuEco.IsOn(_asus),
            GaveUp = RememberGaveUp,
        };
        Profiles = new ProfileService(_asus, _gpu);
        Sensors = new SensorMonitor(_asus, _gpu);
        StartStatusFeed();                              // outros programas (MacShell) leem daqui em vez de medir de novo
        if (handover is null)                           // na passagem ela fica como está: aberta, ou fechada pela pessoa
            MacShellHost.StartWhenFree(Environment.ProcessPath, Config.Load().MacShell);    // a aparência do Mac, se ligada
        Tray = new TrayIcon(this);
        ApplyGameScreen();
        StartGpuWatch();
        if (!trayOnly)
            ShowMainWindow();

        // Limite de carga: reiniciar cancela a "carga completa uma vez" (como no G-Helper) e reaplica o limite.
        var cfgBattery = Config.Load();
        if (cfgBattery.ChargeFullOnce && handover is null)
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
            _ = ReturnToTray();
            bool full = Battery.CheckFullOnce(_asus);
            if (full)
                Tray.Notify("Bateria cheia", Battery.LimitProblem is string problem
                    ? $"A carga completa terminou, mas o limite de carga pode não ter voltado. {problem}"
                    : "A carga completa terminou; o limite de carga voltou.");
            Window?.RefreshBattery();
            _ = CheckStuckGpu();
            _ = CatchUp();
            if (!full) _ = OfferPlugSwitch();           // o aviso que a tela bloqueada ou um jogo adiou; dois juntos, um some
        };
        batteryTimer.Start();

        // Limite de carga, curvas e último perfil: chamadas à BIOS e arquivos, fora da thread da janela
        // (a janela ficava ~1 s parada ao abrir).
        if (handover is null) _ = StartupHardware();
        else
        {
            _notifiedVersion = handover.NotifiedVersion;
            if (handover.OnAc != Battery.OnAc()) ReactToPower("tomada ligada ou desligada");     // mudou bem na passagem
        }

        // Procura atualização 20 s depois de abrir e depois a cada 6 horas (só procura; baixar é com o usuário).
        var updates = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromHours(6) };
        updates.Tick += async (_, _) => await CheckForUpdates();
        Dispatcher.BeginInvoke(new Action(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(20));
            // Sem internet nessa hora, a versão nova só apareceria no menu do ícone 6 horas depois
            for (int retry = 1; !await CheckForUpdates() && retry <= 3; retry++)
                await Task.Delay(TimeSpan.FromMinutes(retry * 3));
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
        // Saiu da tomada (ou voltou) com o programa fechado: a troca automática já escolhe o perfil certo
        if (active is not null && !await FollowPlug("ao abrir")) await SwitchProfile(active);
    }

    private void OnSessionEnding(object? sender, Microsoft.Win32.SessionEndingEventArgs e) =>
        Battery.Apply(_asus, "ao desligar o Windows");

    protected override void OnExit(ExitEventArgs e)
    {
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        Microsoft.Win32.SystemEvents.SessionEnding -= OnSessionEnding;
        StopGpuWatch();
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
            SwitchResult r;
            try { r = Profiles.Apply(name); }
            finally { _switchingTo = null; }       // preso, a troca ao sair da tomada pararia sem aviso
            PublishStatus();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                Tray.Refresh();
                Tray.NotifyWarnings(r);
                Window?.OnSwitched(r);
                _ = CheckStuckGpu();
                RecheckClosedLid();                // a troca pode ter segurado a decisão de hibernar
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
        if (_stopShowing.WaitOne(0)) return;       // esta cópia está saindo: o pedido já foi repassado à próxima
        _showPending = false;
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
        DropNext();                        // senão a cópia à espera da vez abriria depois do "Sair"
        if (_optTask is { IsCompleted: false })
        {
            // Nunca sair com um offset de teste aplicado: cancela e espera a GPU voltar ao padrão.
            _optCts?.Cancel();
            _optTask.Wait(TimeSpan.FromSeconds(30));
        }
        CloseGameScreen();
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
