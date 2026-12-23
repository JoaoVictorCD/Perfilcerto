using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using PerfilCerto.Core;

namespace PerfilCerto.App.UI;

public partial class MainWindow
{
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
        ShowStatus((r.Warnings.Count > 0 ? "" : "✓ ") + $"{ProfileNames.Display(r.Profile)} ativo · trocado em {r.Seconds:0.0} s."
                   + (r.Warnings.Count > 0 ? " " + string.Join(" ", r.Warnings) : ""), r.Warnings.Count > 0);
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
        // O Manual só vira cartão quando está configurado; senão, uma faixa discreta embaixo.
        bool manualCard = cfg.Manual is not null;
        Cards.Columns = manualCard ? 4 : 3;
        ManualStrip.Visibility = manualCard ? Visibility.Collapsed : Visibility.Visible;
        for (int i = 0; i < ProfileNames.All.Length; i++)
        {
            string name = ProfileNames.All[i];
            if (name == ProfileNames.Manual && !manualCard) continue;
            Profile? p = name == ProfileNames.Manual ? cfg.Manual
                       : factory ? ProfileService.FactoryProfile(name)
                       : profiles.TryGetValue(name, out var found) ? found : null;
            Cards.Children.Add(Card(name, Codes[i], p, name == active, factory && name != ProfileNames.Manual, busy, cfg));
        }
        ShowOffsets(factory ? null : profiles);
    }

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
        top.Children.Add(new TextBlock { Text = code + (factory ? " · FÁBRICA" : ""), Style = (Style)FindResource("Label") });
        if (on)
        {
            var badge = new TextBlock { Text = "● ATIVO", FontSize = 11, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Right };
            badge.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            top.Children.Add(badge);
        }
        head.Children.Add(top);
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

        FrameworkElement action;
        if (on)
        {
            action = new TextBlock { Text = "Perfil em uso agora", Style = (Style)FindResource("Note"), Margin = new Thickness(14, 12, 12, 16) };
        }
        else
        {
            var button = new Button
            {
                Content = "ATIVAR",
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
                Text = name == ProfileNames.Manual
                    ? "Ainda não configurado. Configure na versão Python (aba Perfis > Editar)."
                    : "Ainda não medido. Rode a otimização (aba Otimizar) ou use os perfis de fábrica.",
                Style = (Style)FindResource("Note"), Margin = new Thickness(0, 8, 0, 8),
            };
            Grid.SetColumnSpan(missing, 2);
            rows.Children.Add(missing);
        }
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
            AddRow(rows, "Energia", EppText(p.Epp));
            AddRow(rows, "Clock da CPU", p.CpuFreqCapMhz > 0 ? $"até {p.CpuFreqCapMhz} MHz" : "Sem limite");
            AddRow(rows, "Clock da placa", p.GpuClockCapMhz > 0 ? $"até {p.GpuClockCapMhz} MHz" : "Sem limite");
            if (name == ProfileNames.Manual)
                AddRow(rows, "Offsets da placa", $"{p.CoreOffset:+0;-0;0} / {p.MemOffset:+0;-0;0}");
            AddRow(rows, name == ProfileNames.Manual ? "Modo base da ASUS" : "Modo da ASUS", AsusModes.Display(p.AsusMode));
            if (name != ProfileNames.Manual)
                AddRow(rows, "Placa dedicada", name == ProfileNames.Economia && cfg.EcoGpuInEconomy ? "Desligada (Eco)" : "Ligada");
            AddRow(rows, "Ventoinhas", p.FanCpu is null && p.FanGpu is null ? "De fábrica" : "Própria");
        }
        dock.Children.Add(rows);
        return card;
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
