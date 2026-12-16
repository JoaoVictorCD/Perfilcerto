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

public partial class MainWindow
{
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
        {
            var u = Table.Run(" " + unit, "Dim");
            u.FontSize = 12;
            tb.Inlines.Add(u);
        }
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
        ShowPower(r);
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

    // -- energia, bateria e perfil ----------------------------------------------
    private BatteryInfo? _battery;
    private DateTime _batteryAt = DateTime.MinValue;
    private readonly List<(double? Chips, double? System)> _power = new();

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
        _power.Add((chips, system));
        if (_power.Count > 120) _power.RemoveAt(0);
        Show(PowerChips, chips, "W", "0.0");
        Show(PowerSystem, system, "W", "0.0");
        PowerSystemLabel.Text = _battery?.OnAc == false ? "Notebook inteiro (pela bateria)" : "Notebook inteiro (só na bateria)";
        PowerSource.Text = _battery is null ? "" : _battery.OnAc ? "NA TOMADA" : "NA BATERIA";
        DrawPowerChart();
    }

    private void DrawPowerChart()
    {
        var c = PowerChart;
        c.Children.Clear();
        double w = c.ActualWidth, h = c.ActualHeight;
        if (w <= 0 || h <= 0) return;
        double max = 20;
        foreach (var (chips, system) in _power) max = Math.Max(max, Math.Max(chips ?? 0, system ?? 0));
        max = Math.Ceiling(max / 20) * 20;                     // escala em degraus de 20 W
        for (int i = 1; i < 4; i++)
            c.Children.Add(new Line { X1 = 0, X2 = w, Y1 = h * i / 4, Y2 = h * i / 4, Stroke = (Brush)FindResource("Line"), StrokeThickness = 1 });
        c.Children.Add(PowerLine(p => p.System, "Dim", max, w, h));
        c.Children.Add(PowerLine(p => p.Chips, "Ok", max, w, h));
        c.Children.Add(new TextBlock { Text = $"{max:0} W", FontSize = 10, Foreground = (Brush)FindResource("Faint"), Margin = new Thickness(4, 2, 0, 0) });
    }

    private Polyline PowerLine(Func<(double? Chips, double? System), double?> f, string brush, double max, double w, double h)
    {
        var p = new Polyline { Stroke = (Brush)FindResource(brush), StrokeThickness = 1.5 };
        for (int i = 0; i < _power.Count; i++)
        {
            if (f(_power[i]) is not double v) continue;
            double x = w - (_power.Count - 1 - i) * (w / 119.0);
            p.Points.Add(new Point(x, h - Math.Clamp(v / max, 0, 1) * h));
        }
        return p;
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
        bool gpuOff = _history.Count > 0 && _history[^1].GpuOff;
        var rows = new (string Label, string Value)[]
        {
            ("Perfil", active is null ? "nenhum" : ProfileNames.Display(active) + (cfg.Source == Config.SourceFactory ? " (fábrica)" : "")),
            ("Modo da ASUS", mode ?? "—"),
            ("Placa de vídeo dedicada", gpuOff ? "desligada (modo Eco)" : "ligada"),
            ("Limite de carga", cfg.ChargeLimit is int l ? (cfg.ChargeFullOnce ? "100% uma vez" : $"{l}%") : "não definido"),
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
