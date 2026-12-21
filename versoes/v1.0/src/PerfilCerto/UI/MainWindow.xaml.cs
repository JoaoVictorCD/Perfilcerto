using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using PerfilCerto.App.Tray;
using PerfilCerto.Core;
using PerfilCerto.Hardware;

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
    private readonly Stopwatch _watchClock = new();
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
        _timer.Tick += async (_, _) => await Tick();
        _watch.Tick += (_, _) => Watch();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                _timer.Start();
                _shownAt = DateTime.UtcNow;
                _watchClock.Restart();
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
            if (WindowState == WindowState.Minimized) Hide();   // minimizar = ir para o ícone
        };
        RefreshProfiles();
        RefreshUpdate();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyAppearance(Appearance.Load());
    }

    /// <summary>Visual, espaçamento e tamanho do texto, na hora (sem reabrir a janela).</summary>
    public void ApplyAppearance(Appearance a)
    {
        a.Apply(Application.Current.Resources);
        a.ApplyTitleBar(this);
        Root.LayoutTransform = a.Scale == 1.0 ? Transform.Identity : new ScaleTransform(a.Scale, a.Scale);
        RefreshProfiles();                                  // os cartões são montados no código
        if (_diag is not null) ShowDiagnostic(_diag);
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
        ModelBannerTitle.Text = asus ? "ASUS NÃO TESTADO: SÓ PERFIS DE FÁBRICA E LIMITE DE CARGA" : "MODELO NÃO TESTADO: SÓ LEITURA";
        ModelBannerText.Text = TestedModel.BlockedText;
        if (asus)
        {
            ModelBanner.SetResourceReference(Border.BorderBrushProperty, "Warn");
            ModelBannerTitle.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
        }
        var locked = new List<Control> { BtnOpt, BtnCpuCurve, BtnBench, BtnDriversUpdateAll, BtnDriversAll, SrcOwn };
        if (!asus) locked.AddRange(new Control[] { BtnFullOnce, Charge60, Charge80, Charge100, SrcFactory });
        foreach (var c in locked)
        {
            c.IsEnabled = false;
            c.ToolTip = "Desligado: modelo de notebook não testado.";
            ToolTipService.SetShowOnDisabled(c, true);
        }
    }

    private void Watch()
    {
        double gap = _watchClock.Elapsed.TotalMilliseconds;
        _watchClock.Restart();
        if (gap < 400 || DateTime.UtcNow - _hitchLogged < TimeSpan.FromSeconds(10)) return;
        if (DateTime.UtcNow - _shownAt < TimeSpan.FromSeconds(3)) return;   // a janela montando ao abrir não conta
        _hitchLogged = DateTime.UtcNow;
        // Com o notebook em espera moderna o Windows congela o programa por minutos: isso não é travada.
        if (gap >= 30_000)
            Log.Info($"Pausa de {gap / 1000:0} s (o Windows suspendeu o programa ou o notebook dormiu)");
        else
            Log.Info($"Travada: a janela ficou parada {gap - 100:0} ms (aba {CurrentPage()})");
    }

    private string CurrentPage() =>
        new[] { NavMonitor, NavProfiles, NavOpt, NavBench, NavDiag, NavBattery, NavDrivers, NavSettings, NavAbout }
            .FirstOrDefault(n => n.IsChecked == true)?.Content?.ToString()?.Trim() ?? "?";

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageMonitor is null) return;   // ainda montando a janela
        var pages = new (RadioButton Nav, FrameworkElement Page, Action? OnOpen)[]
        {
            (NavMonitor, PageMonitor, null),
            (NavProfiles, PageProfiles, RefreshProfiles),
            (NavOpt, PageOpt, () => { if (!_app.Optimizing) RefreshOptimizeIntro(); }),
            (NavBench, PageBench, () => { if (!_app.Benchmarking) ShowLastBenchmark(); }),
            (NavDiag, PageDiag, () => { if (!_app.Diagnosing) ShowDiagnostic(Diagnostics.LoadLast()); }),
            (NavBattery, PageBattery, RefreshBattery),
            (NavDrivers, PageDrivers, null),
            (NavSettings, PageSettings, () => { ShowAppearance(Appearance.Load()); ShowAsusServices(); ShowMacShell(); ShowWindowsTweaks(); LoadGallery(); }),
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
                    Log.Info($"Abrir a aba {nav.Content?.ToString()?.Trim()} levou {clock.ElapsedMilliseconds} ms");
            }
        }
    }
}
