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
    // -- aba Ajustes: aparência -----------------------------------------------------
    private bool _appearanceUpdating;

    private void ShowAppearance(Appearance a)
    {
        _appearanceUpdating = true;
        ThemeDark.IsChecked = !a.IsLight;
        ThemeLight.IsChecked = a.IsLight;
        DensityNormal.IsChecked = !a.Compact;
        DensityCompact.IsChecked = a.Compact;
        TextNormal.IsChecked = !a.LargeText;
        TextLarge.IsChecked = a.LargeText;
        CornersSquare.IsChecked = !a.Rounded;
        CornersRound.IsChecked = a.Rounded;
        if (AccentChoices.Children.Count == 0)
            foreach (var (key, name, _, _) in Appearance.Accents)
            {
                var rb = new RadioButton { Content = name.ToUpperInvariant(), Tag = key, GroupName = "accent", Style = (Style)FindResource("Seg") };
                rb.Click += Appearance_Click;
                AccentChoices.Children.Add(rb);
            }
        foreach (RadioButton rb in AccentChoices.Children) rb.IsChecked = (string)rb.Tag == a.Accent;
        _appearanceUpdating = false;
    }

    private void Appearance_Click(object sender, RoutedEventArgs e)
    {
        if (_appearanceUpdating) return;
        string accent = AccentChoices.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string
                        ?? Appearance.Default.Accent;
        var a = new Appearance(ThemeLight.IsChecked == true ? Appearance.Light : Appearance.Dark, accent,
                               DensityCompact.IsChecked == true, TextLarge.IsChecked == true, CornersRound.IsChecked == true);
        a.Save();
        ApplyAppearance(a);
        Log.Info($"Aparência: tema {a.Theme}, destaque {a.Accent}, {(a.Compact ? "compacto" : "normal")}, texto {(a.LargeText ? "maior" : "normal")}, cantos {(a.Rounded ? "arredondados" : "retos")}");
    }
}
