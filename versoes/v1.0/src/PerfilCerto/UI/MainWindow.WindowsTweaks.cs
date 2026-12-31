using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PerfilCerto.Core;
using PerfilCerto.Hardware;

namespace PerfilCerto.App.UI;

/// <summary>Aba Personalização: ajustes do Windows.</summary>
public partial class MainWindow
{
    // -- ajustes do Windows -------------------------------------
    private bool _tweaksBusy;

    private void ShowWindowsTweaks(string? message = null)
    {
        WindowsTweakRows.Children.Clear();
        string? group = null;
        foreach (var t in WindowsTweaks.All)
        {
            if (t.Group != group)
            {
                group = t.Group;
                WindowsTweakRows.Children.Add(new TextBlock
                {
                    Text = group, Style = (Style)FindResource("Label"),
                    Margin = new Thickness(0, WindowsTweakRows.Children.Count == 0 ? 0 : 10, 0, 4),
                });
            }
            bool applied, canUndo, unread = false;
            try
            {
                applied = WindowsTweaks.IsApplied(t);
                canUndo = WindowsTweaks.CanUndo(t);
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
            {
                Log.Error($"Ajuste do Windows sem leitura: {t.Title}", ex);
                applied = canUndo = false;
                unread = true;
            }
            var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            var text = new StackPanel();
            var title = new TextBlock { Text = t.Title, TextWrapping = TextWrapping.Wrap, Style = (Style)FindResource("Note") };
            title.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            text.Children.Add(title);
            text.Children.Add(new TextBlock { Text = t.What + (t.After is null ? "" : " " + t.After), TextWrapping = TextWrapping.Wrap, Style = (Style)FindResource("Note") });
            var state = new TextBlock
            {
                Text = unread ? "SEM LEITURA" : applied ? "APLICADO" : "PADRÃO",
                FontFamily = (FontFamily)FindResource("Mono"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 0, 8, 0),
            };
            state.SetResourceReference(TextBlock.ForegroundProperty, unread ? "Warn" : applied ? "Ok" : "Dim");
            Grid.SetColumn(state, 1);
            row.Children.Add(text);
            row.Children.Add(state);
            if (unread) state.ToolTip = "Não deu para ler este ajuste agora. O motivo está no perfilcerto.log; reabra a aba para tentar de novo.";
            else if (!applied || canUndo)
            {
                var button = new Button
                {
                    Content = applied ? "Desfazer" : "Aplicar", Tag = (t, applied), Style = (Style)FindResource("Btn"),
                    VerticalAlignment = VerticalAlignment.Center, IsEnabled = !_tweaksBusy,
                };
                button.Click += WindowsTweak_Click;
                Grid.SetColumn(button, 2);
                row.Children.Add(button);
            }
            else state.ToolTip = "Sem valor de antes guardado: desfaça por onde ele foi aplicado ou, se houver lá, pelas Configurações do Windows.";
            WindowsTweakRows.Children.Add(row);
        }
        if (message is null && WindowsTweaks.BackupLost)
            message = "O arquivo com os valores de antes (backup.json) está estragado e sem cópia: o que já estava aplicado só volta pelas " +
                      "Configurações do Windows. Aplicar um ajuste começa um arquivo novo, e o estragado fica guardado na pasta do MacShell.";
        if (message is not null) WindowsTweaksStatus.Text = message;
    }

    private async void WindowsTweak_Click(object sender, RoutedEventArgs e)
    {
        // O que o botão mostrava, e não o estado de agora: o clique nunca faz o contrário do que está escrito
        if (sender is not Button { Tag: (WindowsTweaks.Tweak t, bool undo) }) return;
        _tweaksBusy = true;
        string message;
        try
        {
            ShowWindowsTweaks(undo ? "Desfazendo..." : "Aplicando...");
            bool changed = await Task.Run(() =>
            {
                if (WindowsTweaks.IsApplied(t) != undo) return false;
                if (undo) WindowsTweaks.Undo(t);
                else WindowsTweaks.Apply(t);
                return true;
            });
            if (changed) Log.Info($"Ajuste do Windows {(undo ? "desfeito" : "aplicado")}: {t.Title}");
            message = !changed ? $"{t.Title}: mudou fora do PerfilCerto, e nada foi mexido. Confira a situação na lista e clique de novo se quiser."
                : $"{t.Title}: {(undo ? "desfeito" : "aplicado")}." + (t.After is null ? "" : " " + t.After);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error($"Ajuste do Windows: {t.Title}", ex);
            message = $"{t.Title}: não foi possível ({ex.Message}).";
        }
        _tweaksBusy = false;
        ShowWindowsTweaks(message);
    }
}
