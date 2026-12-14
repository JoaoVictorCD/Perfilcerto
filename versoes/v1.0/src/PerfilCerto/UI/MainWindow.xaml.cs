using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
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
            "Diagnóstico: já na v1.0 (aba 03).\n\n" +
            "Ainda na versão Python (0.5.4): otimização, pontuação e edição do perfil Manual. " +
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
        PageDiag.Visibility = NavDiag.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageAbout.Visibility = NavAbout.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (NavDiag.IsChecked == true && !_app.Diagnosing) ShowDiagnostic(Diagnostics.LoadLast());
        if (NavAbout.IsChecked == true) RefreshStartup();
        if (NavProfiles.IsChecked == true) RefreshProfiles();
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
