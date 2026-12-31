using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using PerfilCerto.Core;
using PerfilCerto.Hardware;

namespace PerfilCerto.App.UI;

public partial class MainWindow
{
    // -- monitor ------------------------------------------------------------
    private DateTime _sampledAt = DateTime.MinValue;

    /// <summary>A aba Monitor está mesmo na tela? Minimizada no dock, a janela continua "visível" para o WPF.</summary>
    private bool MonitorInView => NavMonitor.IsChecked == true && WindowState != WindowState.Minimized;

    private async Task Tick()
    {
        ShowRunningTest();
        if (_sampling) return;
        _sampling = true;
        try
        {
            if (SensorPace.Due(MonitorInView, DateTime.Now - _sampledAt))
            {
                _sampledAt = DateTime.Now;
                AddReading(await Task.Run(() => _app.Sensors.Sample()));
                ShowGpuProblem();
            }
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

    private void AddReading(Reading r)
    {
        // A mesma leitura pode voltar (o canal de estado acabou de medir): não entra duas vezes no gráfico
        if (_history.Count == 0 || _history[^1].Time != r.Time) _history.Add(r);
        _history.RemoveAll(x => r.Time - x.Time > SensorPace.ChartSpan);
        ShowReading(r);
    }

    private bool _restartingGpu;

    /// <summary>A placa ligada que não responde (visto ao sair do modo Eco): aviso e botão, em vez de só "—".</summary>
    private void ShowGpuProblem()
    {
        var gpu = _app.Profiles.Gpu;
        bool noAnswer = _restartingGpu || (TestedModel.WritesAllowed && _switching is null && !gpu.Hung && gpu.FailingFor > TimeSpan.FromSeconds(20));
        string? stuck = noAnswer || _switching is not null ? null : _app.StuckGpuText;
        bool show = noAnswer || stuck is not null;
        GpuBox.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        // O botão religa a conexão com o driver; aqui ele não ajuda: resta reiniciar o Windows
        BtnGpuRestart.Visibility = stuck is not null ? Visibility.Collapsed : Visibility.Visible;
        BtnGpuRestart.IsEnabled = !_restartingGpu && !_app.Optimizing && !_app.Benchmarking && !_app.Diagnosing;
        GpuBoxText.Text = _restartingGpu
            ? "Reiniciando a placa de vídeo NVIDIA. A tela pode piscar; leva até um minuto."
            : stuck is not null ? stuck
            : gpu.RestartFailed
                ? "A placa NVIDIA foi reiniciada e continua sem responder. Salve o que estiver aberto e reinicie o Windows."
                : "A placa NVIDIA está ligada, mas o driver não responde. Feche jogos e programas que a usam e reinicie a placa; a tela pode piscar.";
    }

    private async void GpuRestart_Click(object sender, RoutedEventArgs e)
    {
        if (_restartingGpu) return;
        _restartingGpu = true;
        ShowGpuProblem();
        try { await Task.Run(() => _app.Profiles.RestartGpu()); }
        catch (Exception ex) { Log.Error("Erro ao reiniciar a placa NVIDIA", ex); }
        finally
        {
            _restartingGpu = false;
            ShowGpuProblem();
            _app.RecheckClosedLid();           // a tampa pode ter fechado no meio
        }
    }

    private static string Num(double? v, string format = "0") => v is double d ? d.ToString(format) : "—";

    /// <summary>Número grande e unidade pequena (antes "3535 MHz" invadia a coluna do lado).</summary>
    private static void Show(TextBlock tb, double? v, string unit, string format = "0")
    {
        string key = Num(v, format) + "|" + unit;
        if (tb.Tag as string == key) return;                    // nada mudou: não mexe no texto (evita refazer o layout)
        tb.Tag = key;
        tb.Inlines.Clear();
        tb.Inlines.Add(new Run(Num(v, format)));
        if (v is not null)
        {
            var u = Table.Run(" " + unit, "Dim");
            u.FontSize = 12;
            tb.Inlines.Add(u);
        }
    }

    private static void ShowText(TextBlock tb, string text)
    {
        if (tb.Tag as string == "=" + text) return;
        tb.Tag = "=" + text;
        tb.Inlines.Clear();
        tb.Inlines.Add(new Run(text));
    }

    /// <summary>O número fica laranja quando esquenta e vermelho perto do limite.</summary>
    private static void ShowHeat(TextBlock tb, HeatLevel level) =>
        tb.SetResourceReference(TextBlock.ForegroundProperty,
                                level switch { HeatLevel.Hot => "Bad", HeatLevel.Warm => "Warn", _ => "Text" });

    private void ShowReading(Reading r)
    {
        Show(CpuTemp, r.CpuTemp, "°C");
        ShowHeat(CpuTemp, Heat.Cpu(r.CpuTemp));
        ShowHeat(GpuTemp, r.GpuOff ? HeatLevel.Normal : Heat.Gpu(r.GpuTemp));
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
            // Clock 0 com a placa ligada = ela está dormindo (sem uso): "parada" em vez de 0 MHz e 0%.
            if (r.GpuMhz == 0)
            {
                ShowText(GpuUtil, "—");
                ShowText(GpuMhz, "parada");
            }
            else
            {
                Show(GpuUtil, r.GpuUtil, "%");
                Show(GpuMhz, r.GpuMhz, "MHz");
            }
            Show(GpuW, r.GpuW, "W", "0.0");
            GpuName.Text = "";
        }
        Show(FanCpu, r.FanCpuRpm, "RPM");
        Show(FanGpu, r.FanGpuRpm, "RPM");
        if (r.Ram is (int u, int t)) { Show(Ram, u / 1024.0, $"/ {t / 1024.0:0.0} GB", "0.0"); } else ShowText(Ram, "—");
        if (r.Vram is (int vu, int vt)) { Show(Vram, vu / 1024.0, $"/ {vt / 1024.0:0.0} GB", "0.0"); } else ShowText(Vram, "—");
        DrawChart(CpuChart, x => x.CpuTemp, x => x.CpuUtil);
        DrawChart(GpuChart, x => x.GpuTemp, x => x.GpuUtil);
        ShowPower(r);
        Footer.Text = $"leitura a cada {SensorPace.Interval(MonitorInView).TotalSeconds:0} s · {r.Time:HH:mm:ss}";
    }

    // Os gráficos são montados uma vez (e de novo só se o tamanho mudar); a cada segundo só os
    // pontos das linhas são trocados. Antes, todo segundo eles eram apagados e recriados.
    private readonly Dictionary<Canvas, (Size Size, Polyline[] Lines)> _charts = new();

    private Polyline[] ChartLines(Canvas c, params string[] brushes)
    {
        var size = new Size(c.ActualWidth, c.ActualHeight);
        if (_charts.TryGetValue(c, out var chart) && chart.Size == size) return chart.Lines;
        c.Children.Clear();
        for (int i = 1; i < 4; i++)
        {
            var line = new Line { X1 = 0, X2 = size.Width, Y1 = size.Height * i / 4, Y2 = size.Height * i / 4, StrokeThickness = 1 };
            line.SetResourceReference(Shape.StrokeProperty, "Line");
            c.Children.Add(line);
        }
        var lines = brushes.Select(b =>
        {
            var p = new Polyline { StrokeThickness = 1.5 };
            p.SetResourceReference(Shape.StrokeProperty, b);
            c.Children.Add(p);
            return p;
        }).ToArray();
        _charts[c] = (size, lines);
        return lines;
    }

    private static PointCollection Points<T>(List<T> data, Func<T, DateTime> time, Func<T, double?> f, double scale, double w, double h)
    {
        var pts = new PointCollection(data.Count);
        for (int i = 0; i < data.Count; i++)
        {
            if (f(data[i]) is not double v) continue;
            pts.Add(new Point(SensorPace.ChartX(time(data[^1]) - time(data[i]), w), h - Math.Clamp(v / scale, 0, 1) * h));
        }
        pts.Freeze();
        return pts;
    }

    private void DrawChart(Canvas c, Func<Reading, double?> temp, Func<Reading, double?> util)
    {
        double w = c.ActualWidth, h = c.ActualHeight;
        if (w <= 0 || h <= 0) return;
        var lines = ChartLines(c, "Dim", "Accent");
        lines[0].Points = Points(_history, x => x.Time, util, 100, w, h);
        lines[1].Points = Points(_history, x => x.Time, temp, 100, w, h);
    }

    // -- energia, bateria e perfil ----------------------------------------------
    private BatteryInfo? _battery;
    private DateTime _batteryAt = DateTime.MinValue;
    private readonly List<(DateTime Time, double? Chips, double? System)> _power = new();

    /// <summary>Consumo somado de CPU e placa de vídeo e, na bateria, o do notebook inteiro
    /// (a bateria informa quanto está entregando). A bateria é lida a cada 5 s (WMI é lento).</summary>
    private void ShowPower(Reading r)
    {
        if (DateTime.UtcNow - _batteryAt > TimeSpan.FromSeconds(5))
        {
            _batteryAt = DateTime.UtcNow;
            _ = Task.Run(Battery.Info).ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully) Dispatcher.BeginInvoke(new Action(() => { _battery = t.Result; ShowBatteryAndState(); }));
            }, TaskScheduler.Default);
        }
        double? chips = r.CpuW is null && r.GpuW is null ? null : (r.CpuW ?? 0) + (r.GpuW ?? 0);
        double? system = _battery is { OnAc: false, RateW: double rate } && rate < 0 ? -rate : null;
        if (_power.Count == 0 || _power[^1].Time != r.Time) _power.Add((r.Time, chips, system));
        _power.RemoveAll(x => r.Time - x.Time > SensorPace.ChartSpan);
        Show(PowerChips, chips, "W", "0.0");
        Show(PowerSystem, system, "W", "0.0");
        PowerSystemLabel.Text = _battery?.OnAc == false ? "— Notebook inteiro" : "— Notebook (só na bateria)";
        PowerSource.Text = _battery is null ? "" : _battery.OnAc ? "Na tomada" : "Na bateria";
        DrawPowerChart();
    }

    private TextBlock? _powerScale;

    private void DrawPowerChart()
    {
        var c = PowerChart;
        double w = c.ActualWidth, h = c.ActualHeight;
        if (w <= 0 || h <= 0) return;
        double max = 20;
        foreach (var (_, chips, system) in _power) max = Math.Max(max, Math.Max(chips ?? 0, system ?? 0));
        max = Math.Ceiling(max / 20) * 20;                     // escala em degraus de 20 W
        var lines = ChartLines(c, "Dim", "Ok");
        if (_powerScale is null || !c.Children.Contains(_powerScale))
        {
            _powerScale = new TextBlock { FontSize = 10, Margin = new Thickness(4, 2, 0, 0) };
            _powerScale.SetResourceReference(TextBlock.ForegroundProperty, "Faint");
            c.Children.Add(_powerScale);
        }
        string scale = $"{max:0} W";
        if (_powerScale.Text != scale) _powerScale.Text = scale;
        lines[0].Points = Points(_power, p => p.Time, p => p.System, max, w, h);
        lines[1].Points = Points(_power, p => p.Time, p => p.Chips, max, w, h);
    }

    private void ShowBatteryAndState()
    {
        var b = _battery;
        if (b?.Percent is int pct)
            Show(BatteryPct, pct, b.Charging ? "% · carregando" : b.OnAc ? "% · na tomada" : "%");
        else ShowText(BatteryPct, "—");
        Show(BatteryHealthPct, b?.HealthPct, "%");

        var cfg = Config.Load();
        string? active = cfg.ActiveProfile;
        var prof = active is null ? null : ProfileService.Resolve(active, cfg);
        string? mode = prof?.AsusMode is int m ? AsusModes.Display(m) : null;
        string gpu = Reading.GpuState(_history.Count > 0 ? _history[^1] : null) switch
        {
            Reading.GpuIsOff => "desligada (modo Eco)",
            Reading.GpuIsOn => "ligada",
            Reading.GpuNoReading => "sem leitura",
            _ => "—",
        };
        var rows = new (string Label, string Value)[]
        {
            ("Perfil", active is null ? "nenhum" : ProfileNames.Label(active, cfg.Source)),
            ("Modo da ASUS do perfil", mode ?? "—"),
            ("Placa de vídeo dedicada", gpu),
            ("Limite de carga", cfg.ChargeLimit is int l ? (cfg.ChargeFullOnce ? "100% uma vez" : $"{l}%")
                                                       + (Battery.LimitProblem is null ? "" : " (não confirmado)") : "não definido"),
        };
        MonitorState.Children.Clear();
        foreach (var (label, value) in rows)
            MonitorState.Children.Add(Table.Row(false, new[]
            {
                new Table.Cell(label, 1, "Dim", Mono: false),
                new Table.Cell(value, 1.2, "Text"),
            }));
    }
}
