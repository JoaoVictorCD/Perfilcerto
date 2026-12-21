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

    // -- aba Ajustes: serviços da ASUS -------------------------------------------------
    private bool _asusServicesBusy;

    private void ShowAsusServices(string? message = null)
    {
        var states = AsusServices.Read();
        var remembered = AsusServices.Remembered();
        AsusServiceRows.Children.Clear();
        foreach (var st in states)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            var name = new TextBlock { Text = st.Entry.What, TextWrapping = TextWrapping.Wrap, Style = (Style)FindResource("Note") };
            name.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            name.ToolTip = st.Entry.Name;
            bool disabled = st.StartType == AsusServices.Disabled;
            var status = new TextBlock
            {
                Text = disabled ? "DESATIVADO" : st.Running ? "RODANDO" : "PARADO",
                FontFamily = (FontFamily)FindResource("Mono"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
            };
            status.SetResourceReference(TextBlock.ForegroundProperty, disabled ? "Ok" : st.Running ? "Warn" : "Dim");
            Grid.SetColumn(status, 1);
            row.Children.Add(name);
            row.Children.Add(status);
            AsusServiceRows.Children.Add(row);
        }
        bool anyActive = states.Any(s => s.StartType != AsusServices.Disabled);
        BtnAsusServices.Visibility = states.Count == 0 || (!anyActive && remembered.Count == 0) ? Visibility.Collapsed : Visibility.Visible;
        BtnAsusServices.Content = anyActive ? "DESATIVAR OS SERVIÇOS" : "REATIVAR COMO ESTAVA";
        BtnAsusServices.IsEnabled = !_asusServicesBusy;
        AsusServicesStatus.Text = message ?? (states.Count == 0
            ? "Nenhum destes serviços está instalado neste notebook."
            : $"{states.Count(s => s.Running)} de {states.Count} rodando agora.");
    }

    private async void AsusServices_Click(object sender, RoutedEventArgs e)
    {
        bool disable = AsusServices.Read().Any(s => s.StartType != AsusServices.Disabled);
        _asusServicesBusy = true;
        BtnAsusServices.IsEnabled = false;
        AsusServicesStatus.Text = disable ? "Desativando..." : "Reativando...";
        string message;
        try
        {
            message = await Task.Run(() =>
            {
                if (disable)
                {
                    var before = AsusServices.Disable();
                    AsusServices.Remember(before);
                    Log.Info($"Serviços da ASUS desativados: {string.Join(", ", before.Keys)}");
                    return $"{before.Count} serviço(s) desativado(s). REATIVAR volta como estava.";
                }
                var saved = AsusServices.Remembered();
                AsusServices.Restore(saved);
                AsusServices.Forget();
                Log.Info($"Serviços da ASUS reativados: {string.Join(", ", saved.Keys)}");
                return $"{saved.Count} serviço(s) reativado(s) como estavam.";
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Serviços da ASUS", ex);
            message = $"Não foi possível: {ex.Message}";
        }
        _asusServicesBusy = false;
        ShowAsusServices(message);
    }

    private bool _macShellBusy;

    /// <summary>Painel da aparência do Mac (MacShell rodando pelo PerfilCerto).</summary>
    private void ShowMacShell(string? message = null)
    {
        bool enabled = Config.Load().MacShell;
        bool running = MacShellHost.IsRunning;
        MacShellState.Text = MacShellHost.Describe(enabled);
        BtnMacShell.Content = enabled ? (running ? "REABRIR A BARRA" : "ABRIR A BARRA")
                            : MacShellHost.OldRunning || MacShellHost.OldInstalled ? "PASSAR PARA O PERFILCERTO" : "LIGAR";
        BtnMacShellOff.Content = MacShellHost.OldInstalled ? "VOLTAR PARA O MACSHELL.EXE" : "DESLIGAR";
        BtnMacShellOff.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        BtnMacShell.IsEnabled = BtnMacShellOff.IsEnabled = !_macShellBusy;
        MacShellStatus.Text = message ?? "";
    }

    private async void MacShell_Click(object sender, RoutedEventArgs e)
    {
        string? exe = Environment.ProcessPath;
        if (exe is null) return;
        _macShellBusy = true;
        ShowMacShell("Aguarde...");
        string message;
        try
        {
            message = await Task.Run(() =>
            {
                var cfg = Config.Load();
                if (!cfg.MacShell) return MacShellHost.Enable(exe, cfg) ?? "Pronto: a barra agora roda pelo PerfilCerto.";
                // Já ligado: reabrir (por exemplo, depois de mexer no config.txt ou se ela foi fechada)
                if (!MacShellHost.Stop(TimeSpan.FromSeconds(10))) return "A barra não fechou a tempo. Tente de novo.";
                MacShellHost.StartIfEnabled(exe, true);
                return "Barra reaberta.";
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Aparência", ex);
            message = $"Não foi possível: {ex.Message}";
        }
        await Task.Delay(1500);              // a barra leva um instante para pegar a trava de instância
        _macShellBusy = false;
        ShowMacShell(message);
    }

    private async void MacShellOff_Click(object sender, RoutedEventArgs e)
    {
        _macShellBusy = true;
        ShowMacShell("Aguarde...");
        string message;
        try
        {
            message = await Task.Run(() => MacShellHost.Disable(Config.Load())
                                          ?? (MacShellHost.OldInstalled ? "Pronto: o MacShell.exe separado voltou." : "Desligado."));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Aparência", ex);
            message = $"Não foi possível: {ex.Message}";
        }
        await Task.Delay(1500);
        _macShellBusy = false;
        ShowMacShell(message);
    }
}
