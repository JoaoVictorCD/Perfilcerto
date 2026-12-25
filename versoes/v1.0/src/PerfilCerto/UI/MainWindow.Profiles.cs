using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using PerfilCerto.Core;

namespace PerfilCerto.App.UI;

public partial class MainWindow
{
    // -- perfis ---------------------------------------------------------------
    private bool _sourceUpdating;

    // Checked, e não Click: leitor de tela e automação marcam a opção sem clicar nela.
    private void Source_Checked(object sender, RoutedEventArgs e)
    {
        if (_sourceUpdating) return;
        string src = sender == SrcFactory ? Config.SourceFactory : Config.SourcePerfilCerto;
        var cfg = Config.Load();
        if (cfg.Unread || cfg.Source != src) _app.SetSource(src);
        else RefreshProfiles();     // o arquivo voltou a ser lido: tira o aviso da leitura que falhou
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
        ShowStatus((r.Warnings.Count > 0 ? "" : "✓ ") + $"{ProfileNames.Display(r.Profile)} ativo · trocado em {r.Seconds:0.0} s."
                   + (r.Warnings.Count > 0 ? " " + string.Join(" ", r.Warnings) : ""), r.Warnings.Count > 0);
        RefreshProfiles();
    }

    /// <summary>A fonte dos perfis não foi gravada: os botões voltam ao que está no arquivo.</summary>
    public void OnSourceNotSaved(string problem)
    {
        ShowStatus(problem, warning: true);
        RefreshProfiles();
    }

    /// <summary>Linha discreta sob a escolha da fonte: verde quando deu certo, laranja quando veio aviso.</summary>
    private void ShowStatus(string text, bool warning = false)
    {
        StatusBox.Visibility = Visibility.Visible;
        StatusText.Text = text;
        StatusText.SetResourceReference(TextBlock.ForegroundProperty, warning ? "Warn" : "Ok");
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
        _sourceUpdating = true;
        SrcOwn.IsChecked = !cfg.Unread && !factory;        // sem ler o arquivo, nenhuma aparece como escolhida
        SrcFactory.IsChecked = !cfg.Unread && factory;
        _sourceUpdating = false;
        SourceNote.Text = cfg.Unread ? "Não deu para ler o config.json agora: a fonte escolhida não aparece. Feche programas que usem o arquivo e abra esta aba de novo."
            : factory
            ? "Modos oficiais da ASUS, plano Equilibrado do Windows e placa de vídeo sem ajustes. Use para comparar."
            : "Ajustes medidos pelo PerfilCerto neste notebook.";
        string? active = cfg.ActiveProfile;
        ShowProfileChip(cfg);
        var profiles = cfg.Profiles;
        bool busy = _switching is not null || _app.Profiles.Switching;
        Cards.Children.Clear();
        // O Manual só aparece quando está configurado (o editor dele ainda está só na versão Python).
        bool manualCard = cfg.Manual is not null;
        Cards.Columns = manualCard ? 4 : 3;
        for (int i = 0; i < ProfileNames.All.Length; i++)
        {
            string name = ProfileNames.All[i];
            if (name == ProfileNames.Manual && !manualCard) continue;
            Profile? p = name == ProfileNames.Manual ? cfg.Manual
                       : factory ? ProfileService.FactoryProfile(name)
                       : profiles.TryGetValue(name, out var found) ? found : null;
            Cards.Children.Add(Card(name, Codes[i], p, name == active, factory && name != ProfileNames.Manual, busy, cfg));
        }
        ShowOffsets(factory || ProfileDetails.IsChecked != true ? null : profiles);
        ScoreNote.Text = _scores is null ? "Lendo a última pontuação..."
            : _scores.Value.When is string when ? $"Pontuação e consumo em carga total, medidos em {when} (aba Pontuação)."
            : "Rode a Pontuação para ver aqui os pontos e o consumo de cada perfil.";
    }

    // A última pontuação: lida ao abrir a aba pela primeira vez e depois de cada rodada nova. null = ainda não lida.
    private (string? When, List<BenchResult> Results)? _scores;

    private void OpenProfiles()
    {
        RefreshProfiles();
        if (_scores is null) _ = LoadScores();
    }

    /// <summary>Lê os relatórios fora da thread da janela e redesenha os cartões. Relatório estragado vale como "sem medida".</summary>
    private async Task LoadScores()
    {
        try
        {
            _scores = await Task.Run(BenchReport.LoadLast) is (_, string when, _, List<BenchResult> results)
                ? (when, results) : (null, new List<BenchResult>());
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or System.Text.Json.JsonException
                                      or System.IO.IOException or UnauthorizedAccessException)
        {
            Log.Error("Perfis: não deu para ler a última pontuação", ex);
            _scores = (null, new List<BenchResult>());
        }
        RefreshProfiles();
    }

    private void ProfileDetails_Changed(object sender, RoutedEventArgs e) => RefreshProfiles();

    /// <summary>Os offsets da placa são os mesmos nos três perfis: aparecem uma vez, acima dos cartões.</summary>
    private void ShowOffsets(Dictionary<string, Profile>? profiles)
    {
        var main = profiles?.Where(kv => kv.Key != ProfileNames.Manual).Select(kv => kv.Value).ToList();
        if (main is null || main.Count == 0 || main.Any(p => p.CoreOffset != main[0].CoreOffset || p.MemOffset != main[0].MemOffset))
        {
            OffsetsBox.Visibility = Visibility.Collapsed;
            return;
        }
        OffsetsBox.Visibility = Visibility.Visible;
        OffsetsText.Inlines.Clear();
        OffsetsText.Inlines.Add(new Run("Em todos os perfis   ") { FontWeight = FontWeights.SemiBold });
        OffsetsText.Inlines.Add(new Run("núcleo da placa "));
        OffsetsText.Inlines.Add(new Run($"{main[0].CoreOffset:+0;-0;0} MHz") { FontFamily = (FontFamily)FindResource("Mono") });
        OffsetsText.Inlines.Add(new Run("   ·   memória da placa "));
        OffsetsText.Inlines.Add(new Run($"{main[0].MemOffset:+0;-0;0} MHz") { FontFamily = (FontFamily)FindResource("Mono") });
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
        card.SetResourceReference(Border.CornerRadiusProperty, "PanelRadius");
        var dock = new DockPanel();
        card.Child = dock;
        var head = new StackPanel { Margin = new Thickness(12, 10, 12, 10) };
        var top = new DockPanel();
        top.Children.Add(new TextBlock { Text = code + (factory ? " · de fábrica" : ""), Style = (Style)FindResource("Label") });
        if (on)
        {
            var badge = new TextBlock { Text = "● Ativo", FontSize = 11, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Right };
            badge.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            top.Children.Add(badge);
        }
        head.Children.Add(top);
        head.Children.Add(new TextBlock
        {
            Text = ProfileNames.Display(name),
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

        FrameworkElement action;
        if (on)
        {
            action = new TextBlock { Text = "Perfil em uso agora", Style = (Style)FindResource("Note"), Margin = new Thickness(14, 12, 12, 16) };
        }
        else
        {
            var button = new Button
            {
                Content = "Ativar",
                Style = (Style)FindResource("BtnPrimary"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(12),
                IsEnabled = p is not null && !busy && TestedModel.CanApply(name, cfg.Source),
            };
            button.Click += (_, _) => _app.SwitchProfile(name);
            action = button;
        }
        DockPanel.SetDock(action, Dock.Bottom);
        dock.Children.Add(action);

        // A coluna da esquerda é um pouco mais larga: nela fica "Eficiente agressivo", o valor mais comprido.
        var rows = new Grid { Margin = new Thickness(12, 2, 12, 0), VerticalAlignment = VerticalAlignment.Top };
        rows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
        rows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (p is null)
        {
            var missing = new TextBlock
            {
                Text = "Ainda não medido. Rode a otimização (aba Otimizar) ou use os perfis de fábrica.",
                Style = (Style)FindResource("Note"), Margin = new Thickness(0, 8, 0, 8),
            };
            Grid.SetColumnSpan(missing, 2);
            rows.Children.Add(missing);
        }
        else
        {
            var score = BenchScore.For(_scores?.Results ?? new List<BenchResult>(), name, factory ? Config.SourceFactory : Config.SourcePerfilCerto);
            AddRow(rows, "Pontuação 3D", score is null ? "Sem medida" : $"{score.Score:N0} pontos");
            AddRow(rows, "Consumo", score?.TotalW is double w ? $"{w:0} W" : "Sem medida");
            AddRow(rows, name == ProfileNames.Manual ? "Modo base da ASUS" : "Modo da ASUS", AsusModes.Display(p.AsusMode));
            if (!factory && name != ProfileNames.Manual)
                AddRow(rows, "Placa dedicada", name == ProfileNames.Economia && cfg.EcoGpuInEconomy ? "Desligada (Eco)" : "Ligada");
            if (ProfileDetails.IsChecked == true) AddTechnicalRows(rows, name, p, factory);
        }
        dock.Children.Add(rows);
        return card;
    }

    /// <summary>Os ajustes que o perfil aplica (botão "Detalhes técnicos").</summary>
    private void AddTechnicalRows(Grid rows, string name, Profile p, bool factory)
    {
        if (factory)
        {
            AddRow(rows, "Plano do Windows", "Equilibrado (padrão)");
            AddRow(rows, "Placa de vídeo", "Sem offsets nem limite");
            AddRow(rows, "Ventoinhas", "Curva de fábrica");
            return;
        }
        AddRow(rows, "Turbo da CPU", Boost(p.BoostMode));
        AddRow(rows, "Energia", EppText(p.Epp));
        AddRow(rows, "Clock da CPU", p.CpuFreqCapMhz > 0 ? $"até {p.CpuFreqCapMhz} MHz" : "Sem limite");
        AddRow(rows, "Clock da placa", p.GpuClockCapMhz > 0 ? $"até {p.GpuClockCapMhz} MHz" : "Sem limite");
        if (name == ProfileNames.Manual)
            AddRow(rows, "Offsets da placa", $"{p.CoreOffset:+0;-0;0} / {p.MemOffset:+0;-0;0}");
        AddRow(rows, "Ventoinhas", p.FanCpu is null && p.FanGpu is null ? "De fábrica" : "Própria");
    }

    /// <summary>Um dado do cartão: rótulo pequeno em cima, valor embaixo, em duas colunas. O que não couber quebra a linha, sem cortar.</summary>
    private void AddRow(Grid rows, string label, string value)
    {
        var cell = new StackPanel { Margin = new Thickness(0, 0, 8, 12) };
        cell.Children.Add(new TextBlock { Text = label, Style = (Style)FindResource("Label"), TextTrimming = TextTrimming.CharacterEllipsis });
        var v = new TextBlock { Text = value, FontSize = 12, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap };
        v.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        cell.Children.Add(v);
        int index = rows.Children.Count;
        if (index % 2 == 0) rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(cell, index / 2);
        Grid.SetColumn(cell, index % 2);
        rows.Children.Add(cell);
    }
}
