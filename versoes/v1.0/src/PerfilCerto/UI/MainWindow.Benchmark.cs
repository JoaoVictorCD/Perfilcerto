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
    // -- pontuação 3D -------------------------------------------------------------
    private string? _benchFolder;
    private readonly List<BenchResult> _benchResults = new();

    private void ShowLastBenchmark()
    {
        var last = Benchmark3D.LoadLast();
        _benchFolder = last?.Folder;
        BtnBenchTxt.Visibility = last is null ? Visibility.Collapsed : Visibility.Visible;
        _benchResults.Clear();
        if (last is (_, string when, List<BenchResult> results))
        {
            _benchResults.AddRange(results);
            BenchStatus.Text = $"Última pontuação: {when}. {Benchmark3D.Summary(_benchResults)}";
        }
        else BenchStatus.Text = "Nenhuma pontuação 3D rodada ainda.";
        RenderBench();
    }

    private async void Bench_Click(object sender, RoutedEventArgs e)
    {
        bool fast = BenchFast.IsChecked == true, both = BenchBoth.IsChecked == true;
        int count = (Config.Load().HasProfiles ? 3 : 0) + (both || !Config.Load().HasProfiles ? 3 : 0);
        var answer = MessageBox.Show(this,
            $"A pontuação troca entre {count} perfis e mede cada um por {(fast ? 20 : 45)} s, com a placa de vídeo em carga total " +
            $"(uns {count * ((fast ? 20 : 45) + 15) / 60 + 1} minutos). Deixe o notebook na tomada e sem jogos ou vídeos.\n\nComeçar agora?",
            "PerfilCerto - pontuação 3D", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        BtnBench.IsEnabled = BenchFast.IsEnabled = BenchFull.IsEnabled = BenchOwn.IsEnabled = BenchBoth.IsEnabled = false;
        BtnBenchCancel.Visibility = Visibility.Visible;
        BtnBenchCancel.IsEnabled = true;
        BtnBenchTxt.Visibility = Visibility.Collapsed;
        BenchPreviewBox.Visibility = Visibility.Visible;
        _benchResults.Clear();
        RenderBench();
        try
        {
            string? folder = await _app.RunBenchmark(fast, both, s => BenchStatus.Text = s,
                r => { _benchResults.Add(r); RenderBench(); }, ShowPreview);
            if (folder is null && _benchResults.Count == 0)
                BenchStatus.Text = "Não deu para começar: espere a troca de perfil, a otimização ou o diagnóstico terminar.";
            else
            {
                _benchFolder = folder;
                BtnBenchTxt.Visibility = folder is null ? Visibility.Collapsed : Visibility.Visible;
                BenchStatus.Text = Benchmark3D.Summary(_benchResults) + " O perfil de antes voltou.";
            }
        }
        finally
        {
            BtnBench.IsEnabled = BenchFast.IsEnabled = BenchFull.IsEnabled = BenchOwn.IsEnabled = BenchBoth.IsEnabled = true;
            BtnBenchCancel.Visibility = Visibility.Collapsed;
            BenchPreviewBox.Visibility = Visibility.Collapsed;
        }
    }

    private void BenchCancel_Click(object sender, RoutedEventArgs e)
    {
        BtnBenchCancel.IsEnabled = false;
        BenchStatus.Text = "Cancelando e voltando ao perfil de antes...";
        _app.CancelBenchmark();
    }

    private void BenchTxt_Click(object sender, RoutedEventArgs e)
    {
        string? file = _benchFolder is null ? null : System.IO.Path.Combine(_benchFolder, "relatorio.txt");
        if (file is not null && System.IO.File.Exists(file))
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
    }

    private void ShowPreview(byte[] bgra)
    {
        int w = (int)Render3D.Width, h = (int)Render3D.Height;
        if (bgra.Length != w * h * 4) return;
        var bmp = System.Windows.Media.Imaging.BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, bgra, w * 4);
        bmp.Freeze();
        BenchPreview.Source = bmp;
    }

    private static readonly double[] BenchWidths = { 1.6, 1.8, 0.7, 0.8, 0.9, 0.7, 0.7, 1.3 };

    private void RenderBench()
    {
        BenchRows.Children.Clear();
        BenchResultsBox.Visibility = _benchResults.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_benchResults.Count == 0) return;
        var (fastest, efficient) = Benchmark3D.Best(_benchResults);
        string[] header = { "PERFIL", "PLACA", "FPS", "1% LENTOS", "CPU + GPU", "FPS/W", "GPU °C", "RESULTADO" };
        BenchRows.Children.Add(Table.Row(true, header.Select((t, i) => new Table.Cell(t, BenchWidths[i])).ToList()));
        foreach (var r in _benchResults)
        {
            string[] texts =
            {
                r.Label + (r == fastest ? "  ▲" : "") + (r == efficient ? "  ◆" : ""), r.Adapter, $"{r.Fps:0.0}", $"{r.LowFps:0.0}",
                r.TotalW is double t ? $"{t:0.0} W" : "—", r.FpsPerWatt is double e ? $"{e:0.00}" : "—",
                r.GpuTemp is int g ? $"{g}" : "—", r.Ok ? "OK" : "FALHOU",
            };
            var cells = texts.Select((t, i) => new Table.Cell(t, BenchWidths[i], i == 7 ? (r.Ok ? "Ok" : "Bad") : i == 0 ? "Text" : "Dim",
                                                              Mono: i >= 2, Tip: i == 7 && !r.Ok ? r.Reason : null)).ToList();
            BenchRows.Children.Add(Table.Row(false, cells));
        }
        var legend = new TextBlock { Text = "▲ mais rápido   ◆ mais eficiente (FPS por watt)", FontSize = 11, Margin = new Thickness(12, 6, 12, 0) };
        legend.SetResourceReference(TextBlock.ForegroundProperty, "Faint");
        BenchRows.Children.Add(legend);
    }
}
