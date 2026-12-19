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
        DensityNormal.IsChecked = !a.Compact;
        DensityCompact.IsChecked = a.Compact;
        TextNormal.IsChecked = !a.LargeText;
        TextLarge.IsChecked = a.LargeText;
        if (VisualChoices.Children.Count == 0)
            foreach (var look in Appearance.Looks)
            {
                var rb = new RadioButton { Content = look.Name.ToUpperInvariant(), Tag = look.Key, GroupName = "visual", Style = (Style)FindResource("Seg") };
                rb.Click += Appearance_Click;
                VisualChoices.Children.Add(rb);
            }
        foreach (RadioButton rb in VisualChoices.Children) rb.IsChecked = (string)rb.Tag == a.Current.Key;
        _appearanceUpdating = false;
    }

    private void Appearance_Click(object sender, RoutedEventArgs e)
    {
        if (_appearanceUpdating) return;
        string visual = VisualChoices.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string
                        ?? Appearance.Default.Visual;
        var a = new Appearance(visual, DensityCompact.IsChecked == true, TextLarge.IsChecked == true);
        a.Save();
        ApplyAppearance(a);
        Log.Info($"Aparência: visual {a.Current.Name}, {(a.Compact ? "compacto" : "normal")}, texto {(a.LargeText ? "maior" : "normal")}");
    }
}
