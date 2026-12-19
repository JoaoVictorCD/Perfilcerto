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
            OptFast.IsEnabled = OptFull.IsEnabled = true;
            BtnOpt.IsEnabled = BtnCpuCurve.IsEnabled = TestedModel.WritesAllowed;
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
        string? file = _optFolder is null ? null : Reports.TextFile(_optFolder);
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

    private static readonly double[] OptWidths = { 1.3, 0.8, 0.8, 0.7, 0.8, 0.9, 0.9, 1.4 };

    /// <summary>Linha das tabelas da otimização (8 colunas; a última é o resultado, colorido).</summary>
    private static Border TableRow(bool header, string c1, string c2, string c3, string c4, string c5, string c6, string c7, string c8,
                                   string resultBrush = "Text")
    {
        string[] texts = { c1, c2, c3, c4, c5, c6, c7, c8 };
        var cells = new List<Table.Cell>();
        for (int i = 0; i < texts.Length; i++)
            cells.Add(new Table.Cell(texts[i], OptWidths[i], i == 7 ? resultBrush : i == 0 ? "Text" : "Dim", Mono: i != 0));
        return Table.Row(header, cells);
    }
}
