using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using PerfilCerto.Core;

namespace PerfilCerto.App.UI;

/// <summary>Aba Personalização: a aparência do Mac.</summary>
public partial class MainWindow
{
    private bool _macShellBusy;
    private MacShellReading _macShellReading = MacShellReading.None;        // o que a aba está mostrando

    /// <summary>Painel da aparência do Mac (MacShell rodando pelo PerfilCerto).</summary>
    private void ShowMacShell(string? message = null)
    {
        bool enabled = Config.Load().MacShell;
        bool running = MacShellHost.IsRunning;
        MacShellState.Text = MacShellHost.Describe(enabled);
        bool oldRunning = !enabled && MacShellHost.OldRunning;
        BtnMacShell.Content = oldRunning ? "Passar para o PerfilCerto" : running ? "Reabrir" : "Abrir";
        BtnMacShell.Visibility = enabled || oldRunning ? Visibility.Visible : Visibility.Collapsed;
        BtnMacShellOff.Content = "Voltar para o MacShell.exe";
        BtnMacShellOff.Visibility = MacShellHost.CanGoBackToOld(enabled) ? Visibility.Visible : Visibility.Collapsed;
        BtnMacShell.IsEnabled = BtnMacShellOff.IsEnabled = !_macShellBusy;
        MacShellStatus.Text = message ?? "";
        ShowFeatures();
        _ = ShowMacShellMemory(enabled);
        ShowMacShellOptions(enabled);
        ShowWallpaper();
        ShowVideoWallpaper();
    }

    // -- opções do config.txt do MacShell ------------------------------------------------
    private bool _macShellOptionsUpdating;

    private void ShowMacShellOptions(bool enabled)
    {
        _macShellOptionsUpdating = true;
        if (MacShellOptionRows.Children.Count == 0)
            foreach (var option in MacShellSettings.Options)
            {
                var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var label = new TextBlock { Text = option.Label, Style = (Style)FindResource("Label"), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
                var choices = new StackPanel { Orientation = Orientation.Horizontal, Tag = option.Key };
                foreach (var (value, name) in option.Choices)
                {
                    var rb = new RadioButton { Content = name, Tag = value, GroupName = "macshell-" + option.Key, Style = (Style)FindResource("Seg") };
                    rb.Checked += MacShellOption_Checked;
                    choices.Children.Add(rb);
                }
                var group = new Border { Style = (Style)FindResource("SegGroup"), Child = choices };
                Grid.SetColumn(group, 1);
                row.Children.Add(label);
                row.Children.Add(group);
                MacShellOptionRows.Children.Add(row);
            }
        _macShellReading = MacShellReading.Load(_macShellReading);
        var values = _macShellReading.Values;
        foreach (var choices in MacShellOptionRows.Children.OfType<Grid>().SelectMany(g => g.Children.OfType<Border>()).Select(b => (StackPanel)b.Child))
            foreach (RadioButton rb in choices.Children)
            {
                rb.IsChecked = values.TryGetValue((string)choices.Tag, out var v) && v == (string)rb.Tag;
                rb.IsEnabled = !_macShellBusy;
            }
        bool any = false;
        foreach (var (row, option) in MacShellOptionRows.Children.OfType<Grid>().Zip(MacShellSettings.Options))
        {
            bool useful = option.For.Any(f => _macShellReading.Installed(f, enabled));
            row.Visibility = useful ? Visibility.Visible : Visibility.Collapsed;
            any |= useful;
        }
        MacShellOptionsNote.Text = _macShellReading.Problem ?? MacShellSettings.Note(_macShellReading.Installed(MacShellFeatures.Bar, enabled));
        MacShellOptionsTitle.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        MacShellOptionsNote.Visibility = any || _macShellReading.Problem is not null ? Visibility.Visible : Visibility.Collapsed;
        _macShellOptionsUpdating = false;
    }

    private async void MacShellOption_Checked(object sender, RoutedEventArgs e)
    {
        if (_macShellOptionsUpdating || sender is not RadioButton rb || rb.Parent is not StackPanel choices) return;
        string key = (string)choices.Tag, value = (string)rb.Tag;
        string? exe = Environment.ProcessPath;
        _macShellBusy = true;
        string message;
        try
        {
            ShowMacShell("Gravando e reabrindo...");
            message = await Task.Run(() =>
            {
                MacShellSettings.Write(key, value);
                Log.Info($"Aparência: MacShell {key}={value}");
                if (!Config.Load().MacShell || exe is null) return "Gravado no config.txt. Vale quando o estilo Mac abrir de novo.";
                return MacShellHost.Restart(exe) ?? "Gravado; o estilo Mac foi reaberto.";
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Aparência", ex);
            message = $"Não foi possível: {Files.Reason(ex)}.";
        }
        await Task.Delay(1500);
        _macShellBusy = false;
        ShowMacShell(message);
    }

    private async void MacShell_Click(object sender, RoutedEventArgs e)
    {
        string? exe = Environment.ProcessPath;
        if (exe is null || _macShellBusy) return;
        _macShellBusy = true;
        PartFeatures.Message = "";
        string message;
        try
        {
            // Abrir a barra fechada também é ativar; reabrir e passar do MacShell.exe, não: ela já está na tela.
            if (!MacShellHost.IsRunning && MacShellReading.Load(_macShellReading).Installed(MacShellFeatures.Bar, Config.Load().MacShell))
            {
                ShowMacShell(CheckingTaskbar);
                if (!await ConfirmTaskbar())
                {
                    _macShellBusy = false;
                    ShowMacShell("Cancelado. Nada mudou.");
                    return;
                }
            }
            ShowMacShell("Aguarde...");
            message = await Task.Run(() =>
            {
                var cfg = Config.Load();
                if (!cfg.MacShell) return MacShellHost.Enable(exe, cfg) ?? "Pronto: a barra agora roda pelo PerfilCerto.";
                // Já ligado: reabrir (por exemplo, depois de mexer no config.txt ou se ela foi fechada)
                return MacShellHost.Restart(exe) ?? "Reaberto.";
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Aparência", ex);
            message = $"Não foi possível: {Files.Reason(ex)}.";
        }
        await Task.Delay(1500);              // a barra leva um instante para pegar a trava de instância
        _macShellBusy = false;
        ShowMacShell(message);
    }

    private async void MacShellOff_Click(object sender, RoutedEventArgs e)
    {
        _macShellBusy = true;
        PartFeatures.Message = "";
        string message;
        try
        {
            ShowMacShell("Aguarde...");
            message = await Task.Run(() => MacShellHost.Disable(Config.Load())
                                          ?? (MacShellHost.OldInstalled ? "Pronto: o MacShell.exe separado voltou." : "Desligado."));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Aparência", ex);
            message = $"Não foi possível: {Files.Reason(ex)}.";
        }
        await Task.Delay(1500);
        _macShellBusy = false;
        ShowMacShell(message);
    }
}
