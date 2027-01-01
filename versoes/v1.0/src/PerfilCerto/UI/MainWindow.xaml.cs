using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PerfilCerto.App.Tray;
using PerfilCerto.Core;

namespace PerfilCerto.App.UI;

/// <summary>
/// Janela principal. Fechar ou minimizar esconde a janela (o programa continua
/// no ícone perto do relógio). Os sensores só são lidos com a janela visível.
/// </summary>
public partial class MainWindow : Window
{
    private readonly App _app;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    // Vigia de travadas: um relógio de 100 ms; se ele atrasa muito, a janela ficou parada e isso vai para o registro.
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly FreezeWatch _freeze = new();
    private DateTime _hitchLogged = DateTime.MinValue;
    private DateTime _shownAt = DateTime.UtcNow;
    private readonly List<Reading> _history = new();
    private bool _reallyClose, _sampling;
    private DateTime _switchStart;
    private string? _switching;
    private List<string> _conflicts = new();
    private DateTime _conflictsAt = DateTime.MinValue;

    private static readonly string[] Codes = { "P-1", "P-2", "P-3", "P-4" };
    private static readonly Dictionary<string, string> Descriptions = new()
    {
        [ProfileNames.Economia] = "O mínimo de consumo para código, vídeo e navegador.",
        [ProfileNames.Equilibrado] = "Só a energia necessária, sem cortes agressivos.",
        [ProfileNames.Desempenho] = "Tudo o que o notebook oferece, nos limites do fabricante.",
        [ProfileNames.Manual] = "Seus ajustes: modo da ASUS, clocks e curvas de ventoinha.",
    };

    public MainWindow(App app)
    {
        _app = app;
        InitializeComponent();
        Icon = AppIcon.ForWindow();
        VersionText.Text = $"// v{App.Version} · testado só no {TestedModel.Name}";
        ApplyModelLock();
        PartFeatures.InstallClicked += Feature_Install;
        PartFeatures.OptionsClicked += Feature_Options;
        ShowShortcutTips();
        CpuTempBox.ToolTip = Heat.Explain(Heat.CpuWarmC, Heat.CpuHotC);
        GpuTempBox.ToolTip = Heat.Explain(Heat.GpuWarmC, Heat.GpuHotC);
        _timer.Tick += async (_, _) => await Tick();
        _watch.Tick += (_, _) => Watch();
        IsVisibleChanged += (_, _) =>
        {
            // Algo ainda rodando: o resultado (como "reinicie para terminar") só existe nesta janela, então ela fica
            HiddenAt = IsVisible || Working || _app.TestRunning ? null : DateTime.UtcNow;
            if (IsVisible)
            {
                _timer.Start();
                _shownAt = DateTime.UtcNow;
                _freeze.Restart();
                _watch.Start();
                _ = Tick();
            }
            else
            {
                _timer.Stop();
                _watch.Stop();
            }
        };
        StateChanged += (_, _) =>
        {
            // Minimizar = ir para o ícone. Com a barra do Mac aberta, fica minimizada no dock, como no macOS
            // (escondida, ela sumia do dock e só voltava pelo ícone).
            if (WindowState == WindowState.Minimized && !MacShellHost.IsRunning) Hide();
        };
        RefreshProfiles();
        RefreshUpdate();
    }

    /// <summary>Desde quando está fechada sem nada em andamento (UTC); null = aberta, ou fechada no meio de algo.</summary>
    public DateTime? HiddenAt { get; private set; }

    /// <summary>Uma tarefa desta janela em andamento, que não pode ser cortada.</summary>
    public bool Working => _installingDrivers || !BtnDrivers.IsEnabled || _macShellBusy || _tweaksBusy || _asusServicesBusy
                           || _restartingGpu || _stressRunning || _batteryWork > 0;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyAppearance(Appearance.Load());
    }

    private Appearance _appearance = Appearance.Default;     // a que está aplicada

    /// <summary>Visual, espaçamento e tamanho do texto, na hora (sem reabrir a janela).</summary>
    public void ApplyAppearance(Appearance a)
    {
        _appearance = a;
        a.Apply(Application.Current.Resources);
        a.ApplyTitleBar(this);
        Root.LayoutTransform = a.Scale == 1.0 ? Transform.Identity : new ScaleTransform(a.Scale, a.Scale);
        RefreshProfiles();                                  // os cartões são montados no código
        if (_diag is not null && !_app.Diagnosing) ShowDiagnostic(_diag);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_reallyClose)
        {
            e.Cancel = true;     // fechar = ir para o ícone; "Sair" no menu do ícone encerra
            Hide();
        }
        base.OnClosing(e);
    }

    public void CloseForReal()
    {
        _reallyClose = true;
        _timer.Stop();
        Close();
    }

    /// <summary>Fora do modelo testado, aviso no topo e botões que gravam no hardware desligados.</summary>
    private void ApplyModelLock()
    {
        if (TestedModel.WritesAllowed) return;
        bool asus = TestedModel.AsusBasicsAllowed;
        ModelBanner.Visibility = Visibility.Visible;
        ModelBannerTitle.Text = asus ? "ASUS não testado: só perfis de fábrica e limite de carga" : "Modelo não testado: só leitura";
        ModelBannerText.Text = TestedModel.BlockedText;
        if (asus)
        {
            ModelBanner.SetResourceReference(Border.BorderBrushProperty, "Warn");
            ModelBannerTitle.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
        }
        var locked = new List<Control> { BtnOpt, BtnCpuCurve, BtnDriversUpdateAll, BtnDriversAll, SrcOwn };
        if (!asus) locked.AddRange(new Control[] { BtnFullOnce, Charge60, Charge80, Charge100, SrcFactory });
        if (TestedModel.BenchCurrentOnly)
        {
            BenchSetLabel.Visibility = BenchSetBox.Visibility = HowBench.Visibility = Visibility.Collapsed;
            BenchFast.Content = "Rápida · ~2 min";
            BenchFull.Content = "Completa · mede duas vezes";
            BenchNote.Text = "Mede o computador como ele está, no estilo do 3DMark: tarefa leve, dois testes gráficos e um de CPU, " +
                             "com conferência de artefatos. Nada é mudado. Só roda com placa NVIDIA, que informa a temperatura.";
        }
        else locked.Add(BtnBench);
        foreach (var c in locked)
        {
            c.IsEnabled = false;
            c.ToolTip = "Desligado: modelo de notebook não testado.";
            ToolTipService.SetShowOnDisabled(c, true);
        }
    }

    private void Watch()
    {
        var lap = _freeze.Restart();
        double gap = lap.GapMs;
        if (gap < 400 || DateTime.UtcNow - _hitchLogged < TimeSpan.FromSeconds(10)) return;
        if (DateTime.UtcNow - _shownAt < TimeSpan.FromSeconds(3)) return;   // a janela montando ao abrir não conta
        _hitchLogged = DateTime.UtcNow;
        // Com o notebook em espera moderna o Windows congela o programa por minutos: isso não é travada.
        if (gap >= 30_000)
            Log.Info($"Pausa de {gap / 1000:0} s (o Windows suspendeu o programa ou o notebook dormiu)");
        else
            Log.Info($"Travada: a janela ficou parada {gap - 100:0} ms (aba {CurrentPage()}), {FreezeWatch.Describe(lap)}");
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageMonitor is null) return;   // ainda montando a janela
        var pages = new (RadioButton Nav, FrameworkElement Page, Action? OnOpen)[]
        {
            (NavMonitor, PageMonitor, () => _ = Tick()),
            (NavProfiles, PageProfiles, OpenProfiles),
            (NavOpt, PageOpt, () => { if (!_app.Optimizing) RefreshOptimizeIntro(); }),
            (NavBench, PageBench, () => { if (!_app.Benchmarking) ShowLastBenchmark(); }),
            (NavDiag, PageDiag, () => { if (!_app.Diagnosing) ShowDiagnostic(Diagnostics.LoadLast()); }),
            (NavBattery, PageBattery, () => { _batteryProblem = null; RefreshBattery(); }),
            (NavDrivers, PageDrivers, ShowLastDriverCheck),
            (NavSettings, PageSettings, OpenSettings),
            (NavAbout, PageAbout, RefreshAbout),
        };
        foreach (var (nav, page, onOpen) in pages)
        {
            bool open = nav.IsChecked == true;
            page.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            if (open && onOpen is not null)
            {
                var clock = Stopwatch.StartNew();
                onOpen();
                if (clock.ElapsedMilliseconds > 150)
                    Log.Info($"Abrir a aba {nav.Content} levou {clock.ElapsedMilliseconds} ms");
            }
        }
        ShowRunningTest();
    }
}
