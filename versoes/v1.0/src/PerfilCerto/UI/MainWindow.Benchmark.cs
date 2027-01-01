using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using PerfilCerto.Core;
using PerfilCerto.Hardware;

namespace PerfilCerto.App.UI;

public partial class MainWindow
{
    // -- pontuação 3D -------------------------------------------------------------
    private string? _benchFolder;
    private readonly List<BenchResult> _benchResults = new();
    private readonly List<StressLoop> _stressLoops = new();
    private bool _stressRunning;
    private string? _benchEnd;           // o fim do último teste: aparece ainda uma vez ao reabrir a aba, para quem estava em outra

    /// <summary>Guarda o fim do teste só para quem estava em outra aba: quem está nesta já o lê.</summary>
    private void KeepBenchEnd(string? text) => _benchEnd = NavBench.IsChecked == true ? null : text;

    private void ShowLastBenchmark()
    {
        var last = BenchReport.LoadLast();
        _benchFolder = last?.Folder;
        BtnBenchTxt.Visibility = last is null ? Visibility.Collapsed : Visibility.Visible;
        _benchResults.Clear();
        if (last is (_, string when, bool fast, List<BenchResult> results))
        {
            _benchResults.AddRange(results);
            BenchStatus.Text = $"Última pontuação ({(fast ? "rápida" : "completa")}): {when}. {BenchScore.Summary(_benchResults)}";
        }
        else BenchStatus.Text = "Nenhuma pontuação 3D rodada ainda neste formato.";
        if (_benchEnd is not null) BenchStatus.Text += "\n" + _benchEnd;
        _benchEnd = null;
        RenderBench();

        _stressLoops.Clear();
        if (BenchReport.LoadLastStress() is (_, string sWhen, Stress3DResult sr))
        {
            _stressLoops.AddRange(sr.Loops);
            StressHead.Text = $"Teste de estresse · {sr.Label} · {sWhen}";
            StressStatus.Text = BenchScore.StressSummary(sr);
            RenderStress(sr.LoopsPlanned);
        }
        else StressBox.Visibility = Visibility.Collapsed;
    }

    private void SetBenchRunning(bool running)
    {
        BtnStress.IsEnabled = BenchFast.IsEnabled = BenchFull.IsEnabled = BenchOwn.IsEnabled = BenchBoth.IsEnabled = !running;
        BtnBench.IsEnabled = !running && (TestedModel.WritesAllowed || TestedModel.BenchCurrentOnly);    // a pontuação troca de perfil
        BtnBenchCancel.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        BtnBenchCancel.IsEnabled = running;
        if (running) BtnBenchTxt.Visibility = Visibility.Collapsed;
        BenchPreviewBox.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Bench_Click(object sender, RoutedEventArgs e)
    {
        bool fast = BenchFast.IsChecked == true, both = BenchBoth.IsChecked == true;
        var cfg = Config.Load();
        var times = fast ? BenchTimes.Fast : BenchTimes.Full;
        int count = (cfg.HasProfiles ? 3 : 0) + (both || !cfg.HasProfiles ? 3 : 0);
        int minutes = (int)Math.Ceiling(count * times.PerProfile / 60);
        if (TestedModel.BenchCurrentOnly) minutes = (int)Math.Ceiling(times.PerProfile / 60);
        if (!await HeatReady()) return;
        var answer = MessageBox.Show(this, TestedModel.BenchCurrentOnly ? CurrentBenchQuestion(minutes) :
            $"A pontuação troca entre {count} perfis{(times.Passes > 1 ? ", duas vezes (ida e volta)," : "")} e roda em cada um o aquecimento, " +
            $"os dois testes gráficos e o de CPU, com a placa de vídeo em carga total (uns {minutes} minutos). Deixe o notebook na " +
            "tomada e sem jogos ou vídeos.\n\nComeçar agora?",
            "PerfilCerto - pontuação 3D", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        SetBenchRunning(true);
        _benchResults.Clear();
        RenderBench();
        try
        {
            string? folder = await _app.RunBenchmark(fast, both, s => BenchStatus.Text = s,
                table => Dispatcher.BeginInvoke(new Action(() =>
                {
                    _benchResults.Clear();
                    _benchResults.AddRange(table);
                    RenderBench();
                })), ShowPreview);
            // Também na bandeja: a medição leva minutos e esta aba pode não estar à vista.
            string? problem = _app.BenchRestore is { Confirmed: false } restore ? restore.Text : null;
            if (problem is not null) _app.Tray.Notify("Pontuação 3D", problem);
            KeepBenchEnd(_app.BenchRestore?.Text);
            if (folder is null && _benchResults.Count == 0)
                BenchStatus.Text = BenchRestore.WithoutResults(_app.BenchRestore);
            else
            {
                _benchFolder = folder;
                await LoadScores();                               // os cartões de Perfis mostram a rodada nova
                BtnBenchTxt.Visibility = folder is null ? Visibility.Collapsed : Visibility.Visible;
                BenchStatus.Text = BenchScore.Summary(_benchResults) + " " + _app.BenchRestore?.Text;
            }
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)                          // a configuração (ou o relatório) não foi lida ou gravada
        {
            Log.Error("Pontuação 3D interrompida", ex);
            BenchStatus.Text = $"A pontuação parou. {ex.Message} {_app.BenchRestore?.Text}".TrimEnd();
            KeepBenchEnd(BenchStatus.Text);
            _app.Tray.Notify("Pontuação 3D", BenchStatus.Text);
        }
        finally
        {
            SetBenchRunning(false);
        }
    }

    /// <summary>Sem a temperatura da placa, onde ela é exigida, o teste não começa, e a janela diz por quê.</summary>
    private async Task<bool> HeatReady()
    {
        if (!TestedModel.HeatRequired) return true;
        bool bench = BtnBench.IsEnabled, heat;
        string before = BenchStatus.Text;
        BtnBench.IsEnabled = BtnStress.IsEnabled = false;          // um segundo clique durante a leitura abriria outra pergunta
        BenchStatus.Text = "Conferindo a temperatura da placa de vídeo...";       // sem placa NVIDIA, pode levar alguns segundos
        try { heat = await _app.GpuHeatReadable(); }
        finally
        {
            BtnBench.IsEnabled = bench;                            // em outras marcas, a pontuação já fica desligada
            BtnStress.IsEnabled = true;
            BenchStatus.Text = before;
        }
        if (heat) return true;
        BenchStatus.Text = HeatGuard.NoHeatText;
        MessageBox.Show(this, HeatGuard.NoHeatText + "\n\nSe este computador tem placa NVIDIA, confira se o driver dela está instalado e tente de novo.",
                        "PerfilCerto - teste não iniciado", MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    /// <summary>A pergunta num PC de mesa: um perfil só e o que não dá para vigiar nele.</summary>
    private static string CurrentBenchQuestion(int minutes) =>
        $"A pontuação mede o computador como ele está agora, sem mudar nada, com a placa de vídeo em carga total (uns {minutes} minutos). " +
        "Feche jogos e vídeos.\n\nO teste para sozinho se a placa NVIDIA chegar perto do limite de temperatura dela, ou se a temperatura " +
        "deixar de ser lida. O calor do processador não para o teste.\n\nComeçar agora?";

    private async void Stress_Click(object sender, RoutedEventArgs e)
    {
        if (!await HeatReady()) return;
        var answer = MessageBox.Show(this,
            $"O teste de estresse roda {Benchmark3D.StressLoops} loops de {Benchmark3D.StressLoopSeconds:0} s seguidos no perfil ativo, " +
            "sem trocar de perfil (5 minutos), e confere se o desempenho se mantém com o calor: passa com o pior loop a pelo menos " +
            $"{Stress3DResult.PassPct:0}% do melhor. Deixe o notebook na tomada.\n\nComeçar agora?",
            "PerfilCerto - teste de estresse", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        SetBenchRunning(true);
        _stressRunning = true;
        _stressLoops.Clear();
        StressBox.Visibility = Visibility.Visible;
        StressHead.Text = "Teste de estresse · rodando";
        StressStatus.Text = $"Loop 1 de {Benchmark3D.StressLoops}...";
        RenderStress(Benchmark3D.StressLoops);
        BenchStatus.Text = "Teste de estresse rodando no perfil ativo.";
        try
        {
            var (folder, result) = await _app.RunStress(loop =>
            {
                _stressLoops.Add(loop);
                StressStatus.Text = $"Loop {loop.Number} de {Benchmark3D.StressLoops}: {loop.Score} pontos, {loop.GpuMhz} MHz, {loop.GpuTemp} °C." +
                                    (loop.Number < Benchmark3D.StressLoops ? $" Rodando o loop {loop.Number + 1}..." : "");
                RenderStress(Benchmark3D.StressLoops);
            }, ShowPreview);
            if (result is null)
            {
                BenchStatus.Text = "Não deu para começar: espere a troca de perfil, a otimização ou o diagnóstico terminar.";
                StressBox.Visibility = _stressLoops.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                return;
            }
            _benchFolder = folder ?? _benchFolder;
            BtnBenchTxt.Visibility = _benchFolder is null ? Visibility.Collapsed : Visibility.Visible;
            StressHead.Text = $"Teste de estresse · {result.Label}";
            StressStatus.Text = BenchScore.StressSummary(result);
            BenchStatus.Text = "Teste de estresse terminado.";
            RenderStress(result.LoopsPlanned);
        }
        finally
        {
            _stressRunning = false;
            SetBenchRunning(false);
        }
    }

    private void BenchCancel_Click(object sender, RoutedEventArgs e)
    {
        BtnBenchCancel.IsEnabled = false;
        BenchStatus.Text = "Cancelando...";
        _app.CancelBenchmark();
    }

    private void BenchTxt_Click(object sender, RoutedEventArgs e)
    {
        string? file = _benchFolder is null ? null : Reports.TextFile(_benchFolder);
        if (file is not null && System.IO.File.Exists(file))
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
    }

    private void ShowPreview(byte[] bgra)
    {
        int w = (int)Render3D.DefaultWidth / Render3D.PreviewStep, h = (int)Render3D.DefaultHeight / Render3D.PreviewStep;
        if (bgra.Length != w * h * 4) return;
        var bmp = System.Windows.Media.Imaging.BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, bgra, w * 4);
        bmp.Freeze();
        BenchPreview.Source = bmp;
    }

    private static readonly double[] BenchWidths = { 2.0, 0.9, 0.8, 0.8, 0.9, 0.8, 0.9 };

    private void RenderBench()
    {
        BenchRows.Children.Clear();
        BenchResultsBox.Visibility = _benchResults.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        GoalsBox.Visibility = Visibility.Collapsed;
        ShowBenchHighlights();
        if (_benchResults.Count == 0) return;
        var (fastest, efficient, tie) = BenchScore.Best(_benchResults);
        // 7 colunas (antes eram 14 e cortavam): o resto fica no detalhe ao passar o mouse na linha.
        string[] header = { "PERFIL", "PONTOS", "GT1 FPS", "GT2 FPS", "CPU + PLACA", "PTS/W", "RESULTADO" };
        BenchRows.Children.Add(Table.Row(true, header.Select((t, i) => new Table.Cell(t, BenchWidths[i])).ToList()));
        bool single = _benchResults.All(r => r.Profile == ProfileNames.Current);
        foreach (var r in _benchResults)
        {
            bool integrated = r.Profile != ProfileNames.Current && r.Adapter.Length > 0 && !r.Adapter.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase);
            string[] texts =
            {
                ProfileNames.Display(r.Profile) + (r.Source == Config.SourceFactory ? " · fábrica" : integrated ? " · integrada" : "")
                    + (single ? "" : (r == fastest ? (tie ? "  ≈" : "  ▲") : "") + (r == efficient ? "  ◆" : "")),
                r.Ok ? $"{r.Score:N0}" : "—",
                $"{r.Gt1Fps:0.0}", $"{r.Gt2Fps:0.0}",
                r.TotalW is double t ? $"{t:0.0} W" : "—", r.PointsPerWatt is double e ? $"{e:0.0}" : "—",
                r.Ok ? (r.Reason.Length > 0 ? "OK *" : "OK") : "FALHOU",
            };
            int last = texts.Length - 1;
            string tip = Tip(r);
            var cells = texts.Select((t, i) => new Table.Cell(t, BenchWidths[i], i == last ? (r.Ok ? "Ok" : "Bad") : i <= 1 ? "Text" : "Dim",
                                                              Mono: i >= 1, Bold: i <= 1,
                                                              Tip: i == last && r.Reason.Length > 0 ? r.Reason + "\n\n" + tip : tip)).ToList();
            BenchRows.Children.Add(Table.Row(false, cells));
        }
        RenderGoals();
        var legend = new TextBlock
        {
            Text = (single ? "* aviso.   " : "▲ maior pontuação   ≈ empate técnico   ◆ mais eficiente (pontos gráficos por watt)   * aviso.   ") +
                   "Passe o mouse numa linha para ver clock, uso e temperatura da placa, a tarefa leve e a margem entre as medições.",
            FontSize = 11, Margin = new Thickness(12, 6, 12, 0), TextWrapping = TextWrapping.Wrap,
        };
        legend.SetResourceReference(TextBlock.ForegroundProperty, "Faint");
        BenchRows.Children.Add(legend);
    }

    private static readonly double[] GoalWidths = { 1.7, 0.6, 0.9, 4.2 };

    /// <summary>Uma seção por perfil (objetivo), com a nota do PerfilCerto e a do de fábrica.</summary>
    private void RenderGoals()
    {
        GoalRows.Children.Clear();
        var goals = ProfileGoals.Evaluate(_benchResults);
        GoalsBox.Visibility = goals.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (goals.Count == 0) return;
        GoalRows.Children.Add(Table.Row(true, new[] { "PERFIL", "NOTA", "RESULTADO", "MÍNIMO DO OBJETIVO E CRITÉRIOS" }
            .Select((t, i) => new Table.Cell(t, GoalWidths[i])).ToList()));
        foreach (var name in ProfileNames.Main)
        {
            var group = goals.Where(g => g.Result.Profile == name).ToList();
            if (group.Count == 0) continue;
            var head = new TextBlock
            {
                Text = $"{ProfileNames.Display(name).ToUpperInvariant()} · {ProfileGoals.GoalText(name)}", FontSize = 11,
                Margin = new Thickness(12, 10, 12, 2), FontWeight = FontWeights.SemiBold,
            };
            head.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            GoalRows.Children.Add(head);
            foreach (var g in group)
            {
                string brush = g.Verdict switch { "ATINGIU" => "Ok", "PARCIAL" => "Warn", _ => "Bad" };
                string criteria = string.Join("  ·  ", g.Criteria.Select(c => $"{c.Name} {c.Detail} ({c.Value * 100:0}%)"));
                string tip = $"Mínimo: {g.GateText}\n" + string.Join("\n", g.Criteria.Select(c =>
                    $"{c.Name} (peso {c.Weight * 100:0}%): {c.Detail}, vale {c.Value * 100:0}% do melhor da rodada"));
                GoalRows.Children.Add(Table.Row(false, new List<Table.Cell>
                {
                    new(g.Result.Label, GoalWidths[0], "Text", Mono: false),
                    new($"{g.Grade}", GoalWidths[1], brush, Bold: true, Tip: tip),
                    new(g.Verdict, GoalWidths[2], brush, Tip: tip),
                    new($"{(g.Gate ? "✓" : "✗")} {g.GateText}\n{criteria}", GoalWidths[3], "Dim", Mono: false, Wrap: true, Tip: tip),
                }));
            }
        }
        var line = new TextBlock { Text = ProfileGoals.Summary(goals), FontSize = 11, Margin = new Thickness(12, 8, 12, 0), TextWrapping = TextWrapping.Wrap };
        line.SetResourceReference(TextBlock.ForegroundProperty, "Faint");
        GoalRows.Children.Add(line);
    }

    private static string Tip(BenchResult r) =>
        $"{r.Label} · placa {r.Adapter}\n" +
        $"Pontos gráficos {r.GraphicsScore:N0} · CPU {r.CpuScore:N0} · 1% mais lentos {r.LowFps:0.0} FPS\n" +
        $"Placa: {(r.GpuMhz is int m ? $"{m} MHz" : "-")}, uso {(r.GpuUtil is int u ? $"{u}%" : "-")}, até {(r.GpuTemp is int gt ? $"{gt} °C" : "-")}" +
        (r.GpuStopC is int stop ? $" (para em {stop} °C)" : "") + "\n" +
        $"Tarefa leve: {r.LightW?.ToString("0.0") ?? "-"} W, {r.LightOnTimePct?.ToString("0.#") ?? "-"}% dos quadros no tempo, " +
        $"resposta da CPU {r.ResponseMs?.ToString("0.0") ?? "-"} ms\n" +
        $"Começou com GPU {r.StartGpuC?.ToString() ?? "-"} °C e CPU {r.StartCpuC?.ToString() ?? "-"} °C" +
        (r.MarginPct is double mg ? $" · margem ±{mg / 2:0.0}% entre ida e volta" : "");

    /// <summary>Os três destaques acima da tabela: maior pontuação, mais eficiente e a última rodada.</summary>
    private void ShowBenchHighlights()
    {
        BenchHighlights.Children.Clear();
        var (fastest, efficient, _) = BenchScore.Best(_benchResults);
        BenchHighlights.Visibility = fastest is null ? Visibility.Collapsed : Visibility.Visible;
        if (fastest is null) return;
        if (fastest.Profile == ProfileNames.Current)          // um só: sem vencedor
        {
            AddHighlight("Pontuação", $"{fastest.Score:N0}", fastest.Adapter);
            if (fastest.PointsPerWatt is double own) AddHighlight("Eficiência", $"{own:0.0}", "pts/W");
            return;
        }
        AddHighlight("Maior pontuação ▲", $"{fastest.Score:N0}", ProfileNames.Label(fastest.Profile, fastest.Source));
        if (efficient?.PointsPerWatt is double ppw)
            AddHighlight("Mais eficiente ◆", $"{ppw:0.0}", "pts/W · " + ProfileNames.Label(efficient.Profile, efficient.Source));
        AddHighlight("Perfis medidos", $"{_benchResults.Count}", _benchResults.All(r => r.Ok) ? "todos ok" : $"{_benchResults.Count(r => !r.Ok)} com problema");
    }

    private void AddHighlight(string title, string value, string note)
    {
        var box = new Border { Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 12, 12), MinWidth = 210 };
        box.SetResourceReference(Border.BackgroundProperty, "Panel");
        box.SetResourceReference(Border.CornerRadiusProperty, "PanelRadius");
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = title, Style = (Style)FindResource("Label") });
        var line = new TextBlock { Margin = new Thickness(0, 4, 0, 0) };
        var big = new Run(value) { FontSize = 22 };
        big.SetResourceReference(TextElement.FontFamilyProperty, "Mono");
        big.SetResourceReference(TextElement.ForegroundProperty, "Text");
        var small = new Run("  " + note) { FontSize = 12 };
        small.SetResourceReference(TextElement.ForegroundProperty, "Dim");
        line.Inlines.Add(big);
        line.Inlines.Add(small);
        stack.Children.Add(line);
        box.Child = stack;
        BenchHighlights.Children.Add(box);
    }

    /// <summary>Uma barra por loop, da altura dos pontos em relação ao melhor loop; a linha marca 97%.</summary>
    private void RenderStress(int planned)
    {
        StressBox.Visibility = Visibility.Visible;
        StressBars.Children.Clear();
        StressBars.Columns = Math.Max(planned, 1);
        int best = _stressLoops.Count > 0 ? _stressLoops.Max(l => l.Score) : 0;
        const double height = 110;
        StressLine.Margin = new Thickness(0, height * (1 - Stress3DResult.PassPct / 100), 0, 0);
        for (int i = 0; i < planned; i++)
        {
            var bar = new Border { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(2, 0, 2, 0) };
            bar.SetResourceReference(Border.CornerRadiusProperty, "BtnRadius");
            if (i < _stressLoops.Count && best > 0)
            {
                var l = _stressLoops[i];
                double pct = 100.0 * l.Score / best;
                bar.Height = Math.Max(2, height * l.Score / best);
                bar.SetResourceReference(Border.BackgroundProperty, pct >= Stress3DResult.PassPct ? "Accent" : "Bad");
                bar.ToolTip = $"Loop {l.Number}: {l.Score} pontos ({pct:0.0}% do melhor)\nGT1 {l.Gt1Fps:0.0} FPS, GT2 {l.Gt2Fps:0.0} FPS\n" +
                              $"{l.GpuMhz} MHz, {l.GpuW:0.0} W, {l.GpuTemp} °C";
            }
            else
            {
                bar.Height = 2;
                bar.SetResourceReference(Border.BackgroundProperty, "Faint");
            }
            StressBars.Children.Add(bar);
        }
        StressLegend.Text = $"Cada barra é um loop de {Benchmark3D.StressLoopSeconds:0} s (passe o mouse para ver os números). " +
                            $"A linha marca {Stress3DResult.PassPct:0}% do melhor loop; barra vermelha = abaixo dela.";
    }
}
