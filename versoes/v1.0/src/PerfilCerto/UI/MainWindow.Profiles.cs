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
        card.SetResourceReference(Border.CornerRadiusProperty, "PanelRadius");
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
            IsEnabled = p is not null && !on && !busy && TestedModel.CanApply(name, cfg.Source),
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
                    : "Ainda não medido. Rode a otimização (aba Otimizar) ou use os perfis de fábrica.",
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
