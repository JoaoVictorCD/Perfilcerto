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
        VersionText.Text = $"// v{App.Version} · C#";
        AboutText.Text =
            $"PerfilCerto {App.Version}: prévia da versão nativa em C#, com janela WPF e ícone na bandeja.\n\n" +
            "Já funciona: monitor, diagnóstico, troca de perfil (do PerfilCerto, de fábrica e Manual), modo Eco e curvas de ventoinha do Manual. " +
            "A troca de perfil fala direto com o Windows, a BIOS e o driver, sem abrir nenhum programa.\n\n" +
            "Otimização (GPU e curva da CPU) e diagnóstico: já na v1.0 (abas 03 e 04).\n\n" +
            "Ainda na versão Python (0.5.4): pontuação e edição do perfil Manual. " +
            "As duas versões usam a mesma pasta de dados, mas não rodam ao mesmo tempo.\n\n" +
            "Software livre (GPL-3.0). Registro de eventos: perfilcerto.log na pasta de dados.";
        _timer.Tick += async (_, _) => await Tick();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { _timer.Start(); _ = Tick(); }
            else _timer.Stop();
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
        // Barra de título escura (Windows 10 20H1+ e 11), para combinar com a janela.
        var hwnd = new WindowInteropHelper(this).Handle;
        int on = 1;
        DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int));        // DWMWA_USE_IMMERSIVE_DARK_MODE
        int caption = 0x000C100D;                                    // #0D100C em COLORREF (BGR)
        DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int));   // DWMWA_CAPTION_COLOR (Windows 11)
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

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

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageMonitor is null) return;   // ainda montando a janela
        PageMonitor.Visibility = NavMonitor.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageProfiles.Visibility = NavProfiles.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageOpt.Visibility = NavOpt.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageDiag.Visibility = NavDiag.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (NavOpt.IsChecked == true && !_app.Optimizing) RefreshOptimizeIntro();
        PageAbout.Visibility = NavAbout.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (NavDiag.IsChecked == true && !_app.Diagnosing) ShowDiagnostic(Diagnostics.LoadLast());
        if (NavAbout.IsChecked == true) RefreshStartup();
        PageBattery.Visibility = NavBattery.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageDrivers.Visibility = NavDrivers.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (NavBattery.IsChecked == true) RefreshBattery();
        if (NavProfiles.IsChecked == true) RefreshProfiles();
    }

    // -- otimização ---------------------------------------------------------------
    private string? _optFolder;
    private DateTime _optStart;
    private string _optStatus = "";
    private readonly DispatcherTimer _optClock = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _optHeader, _pointsHeader, _cpuHeader;

    private void RefreshOptimizeIntro()
    {
        var cp = new Checkpoint(Checkpoint.DefaultPath);
        var last = Optimizer.LoadLast();
        _optFolder = last?.Folder;
        BtnOptTxt.Visibility = last is null ? Visibility.Collapsed : Visibility.Visible;
        if (cp.InProgress)
            OptStatus.Text = "Uma otimização anterior não terminou: ao iniciar, ela continua de onde parou.";
        else if (last is not null)
            OptStatus.Text = $"Última otimização: {last.When}, versão {last.Version}. Resultado: {last.Result}. {last.Message}";
        else
            OptStatus.Text = "Nenhuma otimização rodada ainda.";
    }

    private void Opt_Click(object sender, RoutedEventArgs e) => StartOptimization(cpuOnly: false);

    private void CpuCurve_Click(object sender, RoutedEventArgs e) => StartOptimization(cpuOnly: true);

    private async void StartOptimization(bool cpuOnly)
    {
        bool fast = OptFast.IsChecked == true;
        string text = cpuOnly
            ? $"A curva da CPU leva uns {(fast ? "3" : "8")} minutos, com a CPU e depois a placa de vídeo em carga total. " +
              "Ela decide se o perfil Equilibrado usa o modo Silencioso ou o Equilibrado da ASUS; o ajuste da GPU não muda.\n\n" +
              "Deixe o notebook na tomada e sem outros programas pesados.\n\nComeçar agora?"
            : $"A otimização {(fast ? "rápida leva uns 30" : "completa leva uns 50")} minutos com a placa de vídeo e depois a CPU em carga total.\n\n" +
              "Deixe o notebook na tomada e não use jogos nem vídeos enquanto isso. A tela pode piscar se o driver reiniciar: " +
              "é esperado e o programa trata sozinho. Dá para cancelar a qualquer momento.\n\nComeçar agora?";
        var answer = MessageBox.Show(this, text, "PerfilCerto - otimização", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        BtnOpt.IsEnabled = BtnCpuCurve.IsEnabled = OptFast.IsEnabled = OptFull.IsEnabled = false;
        BtnOptCancel.Visibility = Visibility.Visible;
        BtnOptCancel.IsEnabled = true;
        BtnOptTxt.Visibility = Visibility.Collapsed;
        OptRows.Children.Clear();
        OptPoints.Children.Clear();
        OptCpuRows.Children.Clear();
        _optHeader = _pointsHeader = _cpuHeader = false;
        OptStepsBox.Visibility = OptPointsBox.Visibility = OptCpuBox.Visibility = Visibility.Collapsed;
        OptLogBox.Visibility = Visibility.Visible;
        OptLog.Clear();
        _optStart = DateTime.Now;
        _optStatus = "Começando...";
        _optClock.Tick -= OptClockTick;
        _optClock.Tick += OptClockTick;
        _optClock.Start();
        OptClockTick(null, EventArgs.Empty);
        try
        {
            var r = await _app.RunOptimization(fast, AppendOptLog, OnOptProgress, cpuOnly);
            if (r is null)
            {
                OptStatus.Text = "Não deu para começar: espere a troca de perfil ou o diagnóstico terminar.";
                return;
            }
            _optFolder = r.Folder;
            BtnOptTxt.Visibility = Visibility.Visible;
            OptStatus.Text = (r.Result switch
            {
                "ok" => "Pronto. ",
                "cancelado" => "Cancelado. ",
                "temperatura" => "Terminou no limite de temperatura. ",
                "instavel-de-fabrica" => "A placa falhou sem nenhum ajuste. ",
                _ => "",
            }) + r.Message + (!cpuOnly && r.CpuMessage != "" ? " " + r.CpuMessage : "") +
                (r.ProfilesSaved && !cpuOnly ? " Perfil Equilibrado ativado." : "");
            RefreshProfiles();
        }
        finally
        {
            _optClock.Stop();
            BtnOpt.IsEnabled = BtnCpuCurve.IsEnabled = OptFast.IsEnabled = OptFull.IsEnabled = true;
            BtnOptCancel.Visibility = Visibility.Collapsed;
        }
    }

    private void OptClockTick(object? sender, EventArgs e)
    {
        var t = DateTime.Now - _optStart;
        OptStatus.Text = $"{_optStatus}   ·   {(int)t.TotalMinutes:00}:{t.Seconds:00} decorridos";
    }

    private void OptCancel_Click(object sender, RoutedEventArgs e)
    {
        BtnOptCancel.IsEnabled = false;
        _optStatus = "Cancelando: terminando o passo atual e voltando a GPU ao padrão...";
        _app.CancelOptimization();
    }

    private void OptTxt_Click(object sender, RoutedEventArgs e)
    {
        string? file = _optFolder is null ? null : System.IO.Path.Combine(_optFolder, "relatorio.txt");
        if (file is not null && System.IO.File.Exists(file))
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
    }

    private void AppendOptLog(string line)
    {
        OptLog.AppendText($"[{DateTime.Now:HH:mm:ss}] {line}\n");
        if (OptLog.LineCount > 600) OptLog.Text = OptLog.Text[(OptLog.Text.Length / 3)..];
        OptLog.ScrollToEnd();
    }

    private void OnOptProgress(OptimizeProgress p)
    {
        if (p.Status != "") _optStatus = p.Status;
        if (p.Step is TuneStep s)
        {
            OptStepsBox.Visibility = Visibility.Visible;
            if (!_optHeader)
            {
                OptRows.Children.Add(TableRow(true, "FASE", "NÚCLEO", "MEMÓRIA", "TEMP.", "CONSUMO", "CLOCK", "BANDA", "RESULTADO"));
                _optHeader = true;
            }
            OptRows.Children.Add(TableRow(false, Optimizer.PhaseName(s.Phase), $"+{s.Core}", $"+{s.Mem}", $"{s.MaxGpuTemp} °C",
                $"{s.AvgPowerW:0} W", $"{s.MaxCoreMhz} MHz", s.BandwidthGbps is double b ? $"{b:0} GB/s" : "—",
                s.Ok ? "OK" : $"FALHOU ({s.Reason})", s.Ok ? "Ok" : "Bad"));
        }
        if (p.Point is SweepPoint pt)
        {
            OptPointsBox.Visibility = Visibility.Visible;
            if (!_pointsHeader)
            {
                OptPoints.Children.Add(TableRow(true, "LIMITE", "CLOCK", "DESEMPENHO", "CONSUMO", "TEMP.", "", "", "RESULTADO"));
                _pointsHeader = true;
            }
            OptPoints.Children.Add(TableRow(false, pt.Cap > 0 ? $"{pt.Cap} MHz" : "sem limite", $"{pt.Clock} MHz",
                $"{pt.Rate:0.0} rodadas/s", $"{pt.Watts:0.0} W", $"{pt.Temp} °C", "", "",
                pt.Ok ? "OK" : $"FALHOU ({pt.Reason})", pt.Ok ? "Ok" : "Bad"));
        }
        if (p.CpuPoint is CpuCurvePoint c)
        {
            OptCpuBox.Visibility = Visibility.Visible;
            if (!_cpuHeader)
            {
                OptCpuRows.Children.Add(TableRow(true, "MODO DA ASUS", "DESEMPENHO", "CONSUMO", "TEMP.", "INÍCIO", "CLOCK", "", ""));
                _cpuHeader = true;
            }
            OptCpuRows.Children.Add(TableRow(false, c.Label, $"{c.Rate:0.0} M it/s", c.Watts is double w ? $"{w:0.0} W" : "?",
                c.Temp is int t ? $"{t} °C" : "?", c.StartTemp is int st ? $"{st} °C" : "?", c.Mhz is int m ? $"{m} MHz" : "?", "", ""));
        }
        OptClockTick(null, EventArgs.Empty);
    }

    private Border TableRow(bool header, string c1, string c2, string c3, string c4, string c5, string c6, string c7, string c8,
                            string resultBrush = "Text")
    {
        var g = new Grid();
        foreach (double w in new[] { 1.3, 0.8, 0.8, 0.7, 0.8, 0.9, 0.9, 1.4 })
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
        string[] cells = { c1, c2, c3, c4, c5, c6, c7, c8 };
        for (int i = 0; i < cells.Length; i++)
        {
            var tb = new TextBlock
            {
                Text = cells[i], FontSize = header ? 10 : 12, TextTrimming = TextTrimming.CharacterEllipsis,
                FontFamily = (FontFamily)FindResource(header || i == 0 ? "Sans" : "Mono"),
                Foreground = (Brush)FindResource(header ? "Faint" : i == 7 ? resultBrush : i == 0 ? "Text" : "Dim"),
            };
            Grid.SetColumn(tb, i);
            g.Children.Add(tb);
        }
        return new Border
        {
            BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(0, header ? 0 : 1, 0, 0),
            Padding = new Thickness(12, 5, 12, 5), Child = g,
        };
    }

    // -- diagnóstico ------------------------------------------------------------
    private DiagnosticReport? _diag;
    private string? _diagGroup;

    private static readonly (string Key, string Label)[] CapabilityLabels =
    {
        ("otimizacao_gpu", "Otimização da GPU"), ("limite_clock_gpu", "Limite de clock da GPU"), ("perfis_cpu", "Perfis de CPU"),
        ("monitor_cpu", "Monitor da CPU"), ("monitor_gpu", "Monitor da GPU"), ("temperatura_cpu", "Temperatura da CPU"),
        ("consumo_cpu", "Consumo da CPU"), ("asus_acpi", "Módulo ASUS"), ("asus_modos", "Modos da ASUS"),
        ("asus_eco_gpu", "Modo Eco da GPU"), ("bandeja", "Ícone na bandeja"), ("inicializacao", "Iniciar com o Windows"),
    };

    private void ShowDiagnostic(DiagnosticReport? r)
    {
        _diag = r;
        DiagRows.Children.Clear();
        _diagGroup = null;
        DiagCaps.Children.Clear();
        BtnDiagTxt.Visibility = r is null ? Visibility.Collapsed : Visibility.Visible;
        DiagCapsBox.Visibility = r is { Capabilities.Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        if (r is null)
        {
            DiagSummary.Text = "Nenhum diagnóstico rodado neste PC ainda.";
            return;
        }
        string when = DateTime.TryParse(r.Started, out var t) ? t.ToString("dd/MM/yyyy HH:mm") : r.Started;
        DiagSummary.Text = $"Último diagnóstico: {when}, versão {r.Version}. {r.Message}";
        foreach (var c in r.Checks) AddCheckRow(c);
        foreach (var (key, label) in CapabilityLabels)
        {
            if (!r.Capabilities.TryGetValue(key, out bool on)) continue;
            var tb = new TextBlock { FontSize = 12, Margin = new Thickness(0, 3, 0, 3) };
            tb.Inlines.Add(new Run(on ? "■ " : "□ ") { Foreground = (Brush)FindResource(on ? "Ok" : "Faint") });
            tb.Inlines.Add(new Run(label) { Foreground = (Brush)FindResource(on ? "Text" : "Dim") });
            DiagCaps.Children.Add(tb);
        }
    }

    private void AddCheckRow(Check c)
    {
        if (c.Grupo != _diagGroup)
        {
            _diagGroup = c.Grupo;
            DiagRows.Children.Add(new TextBlock
            {
                Text = c.Grupo.ToUpperInvariant(), Style = (Style)FindResource("PanelHead"),
                Margin = new Thickness(12, DiagRows.Children.Count == 0 ? 10 : 16, 12, 4),
            });
        }
        string brush = c.Estado switch { Check.Ok => "Ok", Check.Aviso => "Warn", Check.Falha => "Bad", _ => "Faint" };
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var state = new TextBlock { Text = c.Estado.ToUpperInvariant(), FontFamily = (FontFamily)FindResource("Mono"), FontSize = 11,
                                    FontWeight = FontWeights.Bold, Foreground = (Brush)FindResource(brush) };
        var name = new TextBlock { Text = c.Nome, FontSize = 12, Foreground = (Brush)FindResource("Text"), TextWrapping = TextWrapping.Wrap,
                                   Margin = new Thickness(0, 0, 10, 0) };
        var detail = new TextBlock { Text = c.Detalhe, FontSize = 12, Foreground = (Brush)FindResource("Dim"), TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(name, 1);
        Grid.SetColumn(detail, 2);
        g.Children.Add(state);
        g.Children.Add(name);
        g.Children.Add(detail);
        DiagRows.Children.Add(new Border
        {
            BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(12, 6, 12, 6), Child = g,
        });
    }

    private async void Diag_Click(object sender, RoutedEventArgs e)
    {
        if (_app.Optimizing)
        {
            DiagSummary.Text = "A otimização está rodando: rode o diagnóstico depois que ela terminar.";
            return;
        }
        BtnDiag.IsEnabled = false;
        BtnDiagTxt.Visibility = Visibility.Collapsed;
        DiagCapsBox.Visibility = Visibility.Collapsed;
        DiagRows.Children.Clear();
        _diagGroup = null;
        int n = 0;
        DiagSummary.Text = _app.Profiles.Switching ? "Esperando a troca de perfil terminar..." : $"Rodando... 0 de {Diagnostics.Count}";
        try
        {
            var r = await _app.RunDiagnostic(c =>
            {
                AddCheckRow(c);
                DiagSummary.Text = $"Rodando... {++n} de {Diagnostics.Count}" +
                                   (c.Nome == "Planos de energia" ? " (agora a CPU fica 8 s em carga total)" : "");
            });
            if (r is not null) ShowDiagnostic(r);
        }
        catch (Exception ex)
        {
            Log.Error("Diagnóstico falhou", ex);
            DiagSummary.Text = $"O diagnóstico parou: {ex.Message}";
        }
        finally
        {
            BtnDiag.IsEnabled = true;
        }
    }

    private void DiagTxt_Click(object sender, RoutedEventArgs e)
    {
        if (_diag is not null && System.IO.File.Exists(_diag.TextFile))
            Process.Start(new ProcessStartInfo(_diag.TextFile) { UseShellExecute = true });
    }

    // -- bateria -----------------------------------------------------------------
    private bool _batteryUpdating;
    private bool? _chargeSupported;

    public async void RefreshBattery()
    {
        if (PageBattery.Visibility != Visibility.Visible) return;
        var asus = _app.Asus;
        _chargeSupported ??= await Task.Run(() => Battery.Supported(asus));
        var info = await Task.Run(Battery.Info);
        var cfg = Config.Load();

        string now = info.Percent is int p ? $"{p}%" : "—";
        string state = info.Charging ? "carregando" : info.OnAc ? "na tomada, sem carregar" : "na bateria";
        if (info.RateW is double r && r != 0) state += r > 0 ? $" a {r:0.0} W" : $", gastando {-r:0.0} W";
        BatteryNow.Text = $"{now}  ·  {state}";
        var health = new List<string>();
        if (info.FullMwh is int full && info.DesignMwh is int design)
            health.Add($"Saúde: carga total de {full / 1000.0:0.0} Wh, de {design / 1000.0:0.0} Wh de fábrica ({info.HealthPct:0}%)");
        if (info.Cycles is int c) health.Add($"{c} ciclos de carga");
        BatteryHealth.Text = health.Count > 0 ? string.Join(" · ", health) + "." : "O Windows não informou a saúde da bateria.";

        _batteryUpdating = true;
        bool supported = _chargeSupported == true;
        Charge60.IsEnabled = Charge80.IsEnabled = Charge100.IsEnabled = BtnFullOnce.IsEnabled = supported;
        int? limit = cfg.ChargeLimit;
        Charge60.IsChecked = limit == 60;
        Charge80.IsChecked = limit == 80;
        Charge100.IsChecked = limit == 100;
        _batteryUpdating = false;
        BtnFullOnce.Content = cfg.ChargeFullOnce ? "CANCELAR A CARGA COMPLETA" : "CARREGAR ATÉ 100% UMA VEZ";
        ChargeStatus.Text = !supported
            ? "Este notebook não tem o limite de carga da BIOS da ASUS."
            : cfg.ChargeFullOnce
                ? $"Carregando até 100% uma vez. Volta para {limit}% quando encher ou quando o notebook reiniciar."
                : limit is int l
                    ? $"Limite de {l}% ({Battery.PresetName(l)}). O PerfilCerto reaplica ao abrir, ao acordar, ao ligar ou tirar da tomada e ao desligar o Windows."
                    : "Nenhum limite escolhido: o PerfilCerto não mexe na carga (vale o que a BIOS ou o MyASUS deixaram).";
    }

    private async void Charge_Checked(object sender, RoutedEventArgs e)
    {
        if (_batteryUpdating || sender is not RadioButton { Tag: string tag } || !int.TryParse(tag, out int pct)) return;
        var asus = _app.Asus;
        bool ok = await Task.Run(() => Battery.SetLimit(asus, pct));
        RefreshBattery();
        if (!ok) ChargeStatus.Text = "A BIOS não aceitou o limite de carga.";
    }

    private async void FullOnce_Click(object sender, RoutedEventArgs e)
    {
        var asus = _app.Asus;
        bool on = !Config.Load().ChargeFullOnce;
        await Task.Run(() => Battery.FullOnce(asus, on));
        RefreshBattery();
    }

    private async void BatteryReport_Click(object sender, RoutedEventArgs e)
    {
        string file = System.IO.Path.Combine(Paths.DataDir, "relatorio-bateria.html");
        ChargeStatus.Text = "Gerando o relatório da bateria do Windows...";
        int code = await Task.Run(() =>
        {
            var psi = new ProcessStartInfo("powercfg", $"/batteryreport /output \"{file}\"")
            {
                CreateNoWindow = true, UseShellExecute = false,
            };
            using var p = Process.Start(psi)!;
            p.WaitForExit(30000);
            return p.HasExited ? p.ExitCode : -1;
        });
        if (code == 0 && System.IO.File.Exists(file))
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
        RefreshBattery();
        if (code != 0) ChargeStatus.Text = "O Windows não gerou o relatório da bateria.";
    }

    // -- drivers -------------------------------------------------------------------
    private List<DriverItem>? _drivers;
    private bool _driversAll;

    private async void Drivers_Click(object sender, RoutedEventArgs e) => await CheckDrivers();

    private async Task CheckDrivers(string? prefix = null)
    {
        BtnDrivers.IsEnabled = false;
        var (model, bios) = DriverUpdates.Current();
        DriversStatus.Text = $"Consultando a página de suporte da ASUS para o {model}...";
        try
        {
            _drivers = await DriverUpdates.CheckAsync();
            int news = _drivers.Count(d => d.Status == "nova");
            int hidden = _drivers.Count(d => d.Status == "nao-detectado");
            var plan = DriverInstaller.Plan(_drivers);
            bool biosNew = _drivers.Any(d => d.IsBios && d.Status == "nova");
            DriversStatus.Text = (prefix ?? "") +
                (news == 0 ? "Tudo em dia. " : $"{news} {(news == 1 ? "atualização disponível" : "atualizações disponíveis")}" +
                    (biosNew ? " (a da BIOS é feita à mão). " : ". ")) +
                $"Modelo {model}, BIOS {bios}. Verificado às {DateTime.Now:HH:mm}." +
                (hidden > 0 ? $" {hidden} itens da lista da ASUS não foram encontrados neste notebook." : "");
            Log.Info($"Drivers: {news} atualizações disponíveis de {_drivers.Count} itens da ASUS");
            BtnDriversAll.Visibility = hidden > 0 ? Visibility.Visible : Visibility.Collapsed;
            BtnDriversUpdateAll.Visibility = plan.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            BtnDriversUpdateAll.Content = $"ATUALIZAR TUDO ({plan.Count})";
            RenderDrivers();
        }
        catch (Exception ex)
        {
            DriversStatus.Text = ex is System.Net.Http.HttpRequestException or TaskCanceledException
                ? Updater.Explain(ex)
                : $"Não foi possível verificar: {ex.Message}";
        }
        finally
        {
            BtnDrivers.IsEnabled = !_installingDrivers;
        }
    }

    private bool _installingDrivers;
    private CancellationTokenSource? _driversCts;

    private void DriversUpdateAll_Click(object sender, RoutedEventArgs e)
    {
        if (_drivers is not null) _ = InstallDrivers(DriverInstaller.Plan(_drivers));
    }

    private void DriversStop_Click(object sender, RoutedEventArgs e)
    {
        _driversCts?.Cancel();
        BtnDriversStop.IsEnabled = false;
        BtnDriversStop.Content = "PARANDO DEPOIS DESTE...";
    }

    private async Task InstallDrivers(List<DriverItem> plan)
    {
        if (plan.Count == 0 || _installingDrivers) return;
        string list = string.Join("\n", plan.Select((d, i) => $"{i + 1}. {d.Title} ({d.Installed ?? "?"} → {d.Version})"));
        var answer = MessageBox.Show(this,
            $"Instalar {(plan.Count == 1 ? "este driver" : $"estes {plan.Count} drivers")}, nesta ordem?\n\n{list}\n\n" +
            "Antes, o PerfilCerto cria um ponto de restauração do Windows. Cada instalador da ASUS abre na tela: " +
            "siga até o fim e o próximo começa sozinho. Deixe o notebook na tomada. A BIOS não entra.",
            "PerfilCerto - drivers", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        _installingDrivers = true;
        _driversCts = new CancellationTokenSource();
        BtnDrivers.IsEnabled = BtnDriversUpdateAll.IsEnabled = false;
        BtnDriversStop.Visibility = Visibility.Visible;
        BtnDriversStop.IsEnabled = true;
        BtnDriversStop.Content = "PARAR DEPOIS DESTE";
        DriversProgress.Visibility = Visibility.Visible;
        RenderDrivers();
        var lines = new List<string>();
        void Show(string current) => DriversProgress.Text = string.Join("\n", lines.Append(current).Where(x => x != ""));
        bool reboot = false;
        int okCount = 0;
        try
        {
            Show("Criando o ponto de restauração do Windows...");
            string rpMessage = "";
            bool rp = await Task.Run(() => DriverInstaller.CreateRestorePoint(out rpMessage));
            Log.Info($"Drivers: {rpMessage}");
            if (!rp)
            {
                var go = MessageBox.Show(this, rpMessage + "\n\nContinuar mesmo assim?", "PerfilCerto - drivers",
                                         MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (go != MessageBoxResult.Yes)
                {
                    lines.Add("Cancelado: sem ponto de restauração.");
                    Show("");
                    return;
                }
            }
            lines.Add(rpMessage);
            for (int i = 0; i < plan.Count; i++)
            {
                if (_driversCts.IsCancellationRequested)
                {
                    lines.Add($"Parado. Faltaram {plan.Count - i}.");
                    break;
                }
                var d = plan[i];
                string head = $"{i + 1}/{plan.Count}  {d.Title} {d.Version}";
                try
                {
                    string result = await DriverInstaller.InstallAsync(d,
                        st => Dispatcher.BeginInvoke(new Action(() => Show($"{head}: {st}"))), CancellationToken.None);
                    reboot |= result.Contains("reinício");
                    okCount++;
                    lines.Add($"{head}: {result}");
                }
                catch (Exception ex)
                {
                    Log.Error($"Drivers: {d.Title} falhou", ex);
                    lines.Add($"{head}: FALHOU ({(ex is System.Net.Http.HttpRequestException ? Updater.Explain(ex) : ex.Message)})");
                }
                Show("");
            }
        }
        finally
        {
            _installingDrivers = false;
            BtnDriversStop.Visibility = Visibility.Collapsed;
            BtnDriversUpdateAll.IsEnabled = true;
        }
        Show("Conferindo as versões de novo...");
        await CheckDrivers($"{okCount} de {plan.Count} instalados. " +
                           (reboot || okCount > 0 ? "Reinicie o notebook para terminar. " : ""));
        Show("");
    }

    private void DriversAll_Click(object sender, RoutedEventArgs e)
    {
        _driversAll = !_driversAll;
        BtnDriversAll.Content = _driversAll ? "ESCONDER OS NÃO DETECTADOS" : "MOSTRAR TAMBÉM OS NÃO DETECTADOS";
        RenderDrivers();
    }

    private void RenderDrivers()
    {
        DriverRows.Children.Clear();
        if (_drivers is null) return;
        DriversBox.Visibility = Visibility.Visible;
        DriverRows.Children.Add(DriverRow(null));
        foreach (var d in _drivers.Where(d => _driversAll || d.Status != "nao-detectado"))
            DriverRows.Children.Add(DriverRow(d));
    }

    private Border DriverRow(DriverItem? d)
    {
        var g = new Grid();
        foreach (double w in new[] { 2.6, 1.0, 1.0, 0.9, 1.0 })
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        bool header = d is null;
        string status = d?.Status switch { "nova" => "NOVA VERSÃO", "em-dia" => "EM DIA", _ => "NÃO DETECTADO" };
        string brush = d?.Status switch { "nova" => "Warn", "em-dia" => "Ok", _ => "Faint" };
        string[] cells = header
            ? new[] { "ITEM", "DISPONÍVEL", "INSTALADO", "DATA", "SITUAÇÃO" }
            : new[] { d!.Title, d.Version, d.Installed ?? "—", d.Date, status };
        for (int i = 0; i < cells.Length; i++)
        {
            var tb = new TextBlock
            {
                Text = cells[i], FontSize = header ? 10 : 12, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0),
                FontFamily = (FontFamily)FindResource(header || i == 0 ? "Sans" : "Mono"),
                Foreground = (Brush)FindResource(header ? "Faint" : i == 4 ? brush : i == 0 ? "Text" : "Dim"),
                ToolTip = header ? null : i == 0 ? $"{d!.Category}: {d.Title}" : null,
            };
            Grid.SetColumn(tb, i);
            g.Children.Add(tb);
        }
        if (d is { Status: "nova" } && DriverUpdates.IsOfficialUrl(d.Url))
        {
            // BIOS: só download, à mão. Driver: instala este pelo mesmo caminho do "Atualizar tudo".
            var btn = new Button
            {
                Content = d.IsBios ? "BAIXAR" : "INSTALAR", Style = (Style)FindResource("Btn"),
                Padding = new Thickness(8, 3, 8, 3), Tag = d, IsEnabled = !_installingDrivers,
            };
            btn.Click += DriverDownload_Click;
            Grid.SetColumn(btn, 5);
            g.Children.Add(btn);
        }
        return new Border
        {
            BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(0, header ? 0 : 1, 0, 0),
            Padding = new Thickness(12, 5, 12, 5), Child = g,
        };
    }

    private void DriverDownload_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DriverItem d } || !DriverUpdates.IsOfficialUrl(d.Url)) return;
        if (!d.IsBios)
        {
            _ = InstallDrivers(new List<DriverItem> { d });
            return;
        }
        {
            var answer = MessageBox.Show(this,
                $"Atualizar a BIOS ({d.Version}) é seguro pelo instalador da ASUS, desde que:\n\n" +
                "• o notebook fique na tomada, com a bateria acima de 20%;\n" +
                "• nada seja desligado ou fechado enquanto a atualização roda (o notebook reinicia sozinho).\n\n" +
                "Abrir o download oficial da ASUS no navegador?",
                "PerfilCerto - BIOS", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;
        }
        Log.Info($"Drivers: abrindo o download de {d.Title} {d.Version}");
        Process.Start(new ProcessStartInfo(d.Url) { UseShellExecute = true });
    }

    // -- iniciar com o Windows ----------------------------------------------------
    private bool _startupOk;

    private void RefreshStartup(string? error = null)
    {
        string? self = Environment.ProcessPath;
        string? cmd = Startup.Command();
        _startupOk = false;
        if (cmd is null)
        {
            StartupText.Text = "Desligado. Ligado, o PerfilCerto abre na bandeja ao entrar no Windows e aplica o último perfil, " +
                               "também na bateria e sem pedir confirmação de administrador.";
            BtnStartup.Content = "LIGAR";
        }
        else if (self is not null && Startup.PointsTo(cmd, self))
        {
            _startupOk = !Startup.HasBatteryOrTimeLimit();
            StartupText.Text = _startupOk
                ? "Ligado: ao entrar no Windows, esta versão abre na bandeja e aplica o último perfil."
                : "Ligado, mas com os padrões do Windows: não abre na bateria e fecha o programa depois de 3 dias.";
            BtnStartup.Content = _startupOk ? "DESLIGAR" : "CORRIGIR";
        }
        else
        {
            StartupText.Text = $"Ligado para outra versão: {cmd}";
            BtnStartup.Content = "ABRIR ESTA VERSÃO AO ENTRAR NO WINDOWS";
        }
        if (error is not null) StartupText.Text += "\n" + error;
    }

    private void Startup_Click(object sender, RoutedEventArgs e)
    {
        string? error = null;
        if (_startupOk)
        {
            Startup.Disable();
            Log.Info("Iniciar com o Windows: desligado");
        }
        else if (Environment.ProcessPath is string self)
        {
            error = Startup.Enable(self);
            Log.Info(error is null ? $"Iniciar com o Windows: ligado ({self})" : $"Iniciar com o Windows falhou: {error}");
        }
        RefreshStartup(error);
    }

    // -- atualizações -----------------------------------------------------------
    public void RefreshUpdate()
    {
        var info = _app.AvailableUpdate;
        UpdateStatusText.Text = $"Versão instalada: {App.Version}. {_app.UpdateStatus}";
        BtnUpdate.Visibility = info is null ? Visibility.Collapsed : Visibility.Visible;
        BtnUpdate.Content = info is null ? "" : $"ATUALIZAR PARA {info.Version}";
        ChipUpdate.Visibility = BtnUpdate.Visibility;
        ChipUpdate.Content = info is null ? "" : $"VERSÃO {info.Version} DISPONÍVEL";
        TokenState.Text = Updater.HasToken ? "Chave salva neste PC." : "Nenhuma chave salva.";
    }

    private void ChipUpdate_Click(object sender, RoutedEventArgs e) => NavAbout.IsChecked = true;

    private async void Check_Click(object sender, RoutedEventArgs e)
    {
        BtnCheck.IsEnabled = false;
        UpdateStatusText.Text = "Verificando...";
        await _app.CheckForUpdates();
        BtnCheck.IsEnabled = true;
    }

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        BtnUpdate.IsEnabled = BtnCheck.IsEnabled = false;
        var progress = new Progress<double>(f => UpdateStatusText.Text = $"Baixando... {f:P0}");
        string? error = await _app.InstallUpdate(progress);
        if (error is not null)
        {
            UpdateStatusText.Text = error;
            BtnUpdate.IsEnabled = BtnCheck.IsEnabled = true;
        }
    }

    private async void SaveToken_Click(object sender, RoutedEventArgs e)
    {
        Updater.SaveToken(TokenBox.Password);
        TokenBox.Clear();
        RefreshUpdate();
        UpdateStatusText.Text = "Chave salva. Verificando...";
        await _app.CheckForUpdates();
    }

    private void DeleteToken_Click(object sender, RoutedEventArgs e)
    {
        Updater.DeleteToken();
        RefreshUpdate();
    }

    private void OpenData_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Paths.DataDir}\"") { UseShellExecute = true });

    // -- monitor ------------------------------------------------------------
    private async Task Tick()
    {
        if (_sampling) return;
        _sampling = true;
        try
        {
            var r = await Task.Run(() => _app.Sensors.Sample());
            _history.Add(r);
            if (_history.Count > 120) _history.RemoveAt(0);
            ShowReading(r);
            if (DateTime.UtcNow - _conflictsAt > TimeSpan.FromSeconds(10))
            {
                _conflictsAt = DateTime.UtcNow;
                _conflicts = await Task.Run(Apps.ConflictingRunning);
                ShowConflicts();
            }
            if (_switching is not null)
                ShowStatus($"Aplicando {ProfileNames.Display(_switching)}... {(DateTime.Now - _switchStart).TotalSeconds:0} s"
                           + ((DateTime.Now - _switchStart).TotalSeconds > 6 ? " (religar ou desligar a placa de vídeo leva alguns segundos)" : ""));
        }
        catch (Exception ex) { Log.Error("Erro ao ler os sensores", ex); }
        finally { _sampling = false; }
    }

    private static string Num(double? v, string format = "0") => v is double d ? d.ToString(format) : "—";

    /// <summary>Número grande e unidade pequena (antes "3535 MHz" invadia a coluna do lado).</summary>
    private static void Show(TextBlock tb, double? v, string unit, string format = "0")
    {
        tb.Inlines.Clear();
        tb.Inlines.Add(new Run(Num(v, format)));
        if (v is not null)
            tb.Inlines.Add(new Run(" " + unit) { FontSize = 12, Foreground = (Brush)tb.FindResource("Dim") });
    }

    private static void ShowText(TextBlock tb, string text)
    {
        tb.Inlines.Clear();
        tb.Inlines.Add(new Run(text));
    }

    private void ShowReading(Reading r)
    {
        Show(CpuTemp, r.CpuTemp, "°C");
        Show(CpuUtil, r.CpuUtil, "%");
        Show(CpuMhz, r.CpuMhz, "MHz");
        Show(CpuW, r.CpuW, "W", "0.0");
        if (r.GpuOff)
        {
            foreach (var tb in new[] { GpuTemp, GpuUtil, GpuMhz, GpuW }) ShowText(tb, "OFF");
            GpuName.Text = "desligada (modo Eco)";
        }
        else
        {
            Show(GpuTemp, r.GpuTemp, "°C");
            Show(GpuUtil, r.GpuUtil, "%");
            Show(GpuMhz, r.GpuMhz, "MHz");
            Show(GpuW, r.GpuW, "W", "0.0");
            GpuName.Text = "";
        }
        Show(FanCpu, r.FanCpuRpm, "RPM");
        Show(FanGpu, r.FanGpuRpm, "RPM");
        if (r.Ram is (int u, int t)) { Show(Ram, u / 1024.0, $"/ {t / 1024.0:0.0} GB", "0.0"); } else ShowText(Ram, "—");
        if (r.Vram is (int vu, int vt)) { Show(Vram, vu / 1024.0, $"/ {vt / 1024.0:0.0} GB", "0.0"); } else ShowText(Vram, "—");
        DrawChart(CpuChart, x => x.CpuTemp, x => x.CpuUtil);
        DrawChart(GpuChart, x => x.GpuTemp, x => x.GpuUtil);
        Footer.Text = $"leitura a cada 1 s · {r.Time:HH:mm:ss}";
    }

    private void DrawChart(Canvas c, Func<Reading, double?> temp, Func<Reading, double?> util)
    {
        c.Children.Clear();
        double w = c.ActualWidth, h = c.ActualHeight;
        if (w <= 0 || h <= 0) return;
        for (int i = 1; i < 4; i++)
            c.Children.Add(new Line { X1 = 0, X2 = w, Y1 = h * i / 4, Y2 = h * i / 4, Stroke = (Brush)FindResource("Line"), StrokeThickness = 1 });
        c.Children.Add(Poly(util, (Brush)FindResource("Dim"), w, h));
        c.Children.Add(Poly(temp, (Brush)FindResource("Accent"), w, h));
    }

    private Polyline Poly(Func<Reading, double?> f, Brush brush, double w, double h)
    {
        var p = new Polyline { Stroke = brush, StrokeThickness = 1.5 };
        for (int i = 0; i < _history.Count; i++)
        {
            if (f(_history[i]) is not double v) continue;
            double x = w - (_history.Count - 1 - i) * (w / 119.0);
            p.Points.Add(new Point(x, h - Math.Clamp(v, 0, 100) / 100 * h));
        }
        return p;
    }

    // -- perfis ---------------------------------------------------------------
    private void Source_Click(object sender, RoutedEventArgs e)
    {
        string src = sender == SrcFactory ? Config.SourceFactory : Config.SourcePerfilCerto;
        if (Config.Load().Source != src) _app.SetSource(src);
    }

    public void OnSwitchStarted(string name)
    {
        _switching = name;
        _switchStart = DateTime.Now;
        ShowStatus($"Aplicando {ProfileNames.Display(name)}...");
        RefreshProfiles();
    }

    public void OnSwitched(SwitchResult r)
    {
        _switching = null;
        ShowStatus($"{ProfileNames.Display(r.Profile)} ativo ({r.Seconds:0.0} s)."
                   + (r.Warnings.Count > 0 ? " " + string.Join(" ", r.Warnings) : ""));
        RefreshProfiles();
    }

    private void ShowStatus(string text)
    {
        StatusBox.Visibility = Visibility.Visible;
        StatusText.Text = text;
    }

    private void ShowConflicts()
    {
        ConflictBox.Visibility = _conflicts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ConflictText.Text = _conflicts.Count == 0 ? "" :
            $"{string.Join(" e ", _conflicts)} aberto: ele também troca o modo da ASUS e os ajustes da placa de vídeo. " +
            "Com os dois abertos, cada troca de perfil demora e os valores mudam sozinhos. Feche-o enquanto usa o PerfilCerto.";
    }

    public void RefreshProfiles()
    {
        var cfg = Config.Load();
        bool factory = cfg.Source == Config.SourceFactory;
        SrcOwn.IsChecked = !factory;
        SrcFactory.IsChecked = factory;
        SourceNote.Text = factory
            ? "Modos oficiais da ASUS, plano Equilibrado do Windows e placa de vídeo sem ajustes. Use para comparar."
            : "Ajustes medidos pelo PerfilCerto neste notebook.";
        string? active = cfg.ActiveProfile;
        ChipProfile.Text = "PERFIL  " + (active is null ? "NENHUM" : ProfileNames.Display(active).ToUpperInvariant())
                           + (factory && active != ProfileNames.Manual && active is not null ? " · FÁBRICA" : "");
        var profiles = cfg.Profiles;
        bool busy = _switching is not null || _app.Profiles.Switching;
        Cards.Children.Clear();
        for (int i = 0; i < ProfileNames.All.Length; i++)
        {
            string name = ProfileNames.All[i];
            Profile? p = name == ProfileNames.Manual ? cfg.Manual
                       : factory ? ProfileService.FactoryProfile(name)
                       : profiles.TryGetValue(name, out var found) ? found : null;
            Cards.Children.Add(Card(name, Codes[i], p, name == active, factory && name != ProfileNames.Manual, busy, cfg));
        }
    }

    private static string Boost(int v) => v switch { 0 => "Desligado", 2 => "Agressivo", 4 => "Eficiente agressivo", 1 => "Ligado", 3 => "Eficiente", _ => v.ToString() };
    private static string EppText(int v) => $"{v} · " + (v <= 20 ? "desempenho" : v >= 70 ? "economia" : "meio-termo");

    private Border Card(string name, string code, Profile? p, bool on, bool factory, bool busy, Config cfg)
    {
        var accent = (Brush)FindResource("Accent");
        var card = new Border
        {
            Background = (Brush)FindResource("Panel"),
            BorderBrush = on ? accent : (Brush)FindResource("Line2"),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 12, 12),
        };
        var dock = new DockPanel();
        card.Child = dock;
        var head = new StackPanel { Margin = new Thickness(12, 10, 12, 10) };
        head.Children.Add(new TextBlock
        {
            Text = code + (factory ? " · FÁBRICA" : "") + (on ? " · ATIVO" : ""),
            Style = (Style)FindResource("Label"),
        });
        head.Children.Add(new TextBlock
        {
            Text = ProfileNames.Display(name).ToUpperInvariant(),
            FontSize = 18, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 4, 0, 4),
            Foreground = on ? accent : (Brush)FindResource("Text"),
        });
        head.Children.Add(new TextBlock
        {
            Text = factory ? "Como o notebook vem da ASUS, para comparar." : Descriptions[name],
            Style = (Style)FindResource("Note"),
        });
        DockPanel.SetDock(head, Dock.Top);
        dock.Children.Add(head);

        var button = new Button
        {
            Content = on ? "ATIVO" : "ATIVAR",
            Style = (Style)FindResource("Btn"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(12),
            IsEnabled = p is not null && !on && !busy,
        };
        button.Click += (_, _) => _app.SwitchProfile(name);
        DockPanel.SetDock(button, Dock.Bottom);
        dock.Children.Add(button);

        var rows = new StackPanel();
        if (p is null)
            rows.Children.Add(new TextBlock
            {
                Text = name == ProfileNames.Manual
                    ? "Ainda não configurado. Configure na versão Python (aba Perfis > Editar)."
                    : "Ainda não medido. Rode a otimização (versão Python) ou use os perfis de fábrica.",
                Style = (Style)FindResource("Note"), Margin = new Thickness(12, 8, 12, 8),
            });
        else if (factory)
        {
            AddRow(rows, "Modo da ASUS", AsusModes.Display(p.AsusMode));
            AddRow(rows, "Plano do Windows", "Equilibrado (padrão)");
            AddRow(rows, "Placa de vídeo", "Sem offsets nem limite");
            AddRow(rows, "Ventoinhas", "Curva de fábrica");
        }
        else
        {
            AddRow(rows, "Turbo da CPU", Boost(p.BoostMode));
            AddRow(rows, "Preferência de energia", EppText(p.Epp));
            AddRow(rows, "Clock máx. da CPU", p.CpuFreqCapMhz > 0 ? $"{p.CpuFreqCapMhz} MHz" : "Sem limite");
            AddRow(rows, "Clock máx. da GPU", p.GpuClockCapMhz > 0 ? $"{p.GpuClockCapMhz} MHz" : "Sem limite");
            AddRow(rows, "Offsets da GPU", $"{p.CoreOffset:+0;-0;0} / {p.MemOffset:+0;-0;0} MHz");
            AddRow(rows, name == ProfileNames.Manual ? "Modo base da ASUS" : "Modo da ASUS", AsusModes.Display(p.AsusMode));
            if (name == ProfileNames.Manual)
                AddRow(rows, "Ventoinhas CPU / GPU", $"{(p.FanCpu is null ? "De fábrica" : "Própria")} / {(p.FanGpu is null ? "De fábrica" : "Própria")}");
            else
                AddRow(rows, "Placa dedicada", name == ProfileNames.Economia && cfg.EcoGpuInEconomy ? "Desligada (modo Eco)" : "Ligada");
        }
        dock.Children.Add(rows);
        return card;
    }

    private void AddRow(Panel rows, string label, string value)
    {
        var g = new Grid { Margin = new Thickness(0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var border = new Border { BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 6, 12, 6), Child = g };
        var l = new TextBlock { Text = label, Style = (Style)FindResource("Label"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var v = new TextBlock { Text = value, FontFamily = (FontFamily)FindResource("Mono"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)FindResource("Text") };
        Grid.SetColumn(v, 1);
        g.Children.Add(l);
        g.Children.Add(v);
        rows.Children.Add(border);
    }
}
