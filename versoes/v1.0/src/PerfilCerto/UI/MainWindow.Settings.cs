using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PerfilCerto.Core;
using PerfilCerto.Hardware;

namespace PerfilCerto.App.UI;

public partial class MainWindow
{
    // -- aba Personalização: aparência -----------------------------------------------------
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
                var card = new StackPanel();
                card.Children.Add(LookPreview.Build(look));
                card.Children.Add(new TextBlock { Text = look.Name, FontSize = 12, Margin = new Thickness(8, 5, 8, 6) });
                var rb = new RadioButton { Content = card, Tag = look.Key, GroupName = "visual", Style = (Style)FindResource("LookCard") };
                AutomationProperties_SetName(rb, "Visual " + look.Name);
                rb.Checked += Appearance_Checked;
                VisualChoices.Children.Add(rb);
            }
        foreach (RadioButton rb in VisualChoices.Children) rb.IsChecked = (string)rb.Tag == a.Current.Key;
        _appearanceUpdating = false;
    }

    private void Appearance_Checked(object sender, RoutedEventArgs e)
    {
        if (_appearanceUpdating) return;
        string visual = VisualChoices.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string
                        ?? Appearance.Default.Visual;
        var a = new Appearance(visual, DensityCompact.IsChecked == true, TextLarge.IsChecked == true);
        if (a.Save() is string problem)
        {
            ShowAppearance(_appearance);                       // os botões voltam ao que está valendo
            MessageBox.Show(this, problem, "PerfilCerto - aparência", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        ApplyAppearance(a);
        Log.Info($"Aparência: visual {a.Current.Name}, {(a.Compact ? "compacto" : "normal")}, texto {(a.LargeText ? "maior" : "normal")}");
    }

    // -- aba Personalização: serviços da ASUS -------------------------------------------------
    private bool _asusServicesBusy;
    private bool _asusServicesTried;                       // já tentou e sobrou algum: o botão precisa oferecer "Reativar"
    private bool _asusServicesDisable;                     // o que o botão mostra; o clique faz isso, mesmo se algo mudar antes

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
                Text = st.Running ? "RODANDO" : disabled ? "DESATIVADO" : "PARADO",
                FontFamily = (FontFamily)FindResource("Mono"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
            };
            status.SetResourceReference(TextBlock.ForegroundProperty, st.Running ? "Warn" : disabled ? "Ok" : "Dim");
            Grid.SetColumn(status, 1);
            row.Children.Add(name);
            row.Children.Add(status);
            AsusServiceRows.Children.Add(row);
        }
        _asusServicesDisable = states.Any(s => s.Active) && (!_asusServicesTried || remembered.Count == 0);
        BtnAsusServices.Visibility = !_asusServicesDisable && remembered.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        BtnAsusServices.Content = _asusServicesDisable ? "Desativar os serviços" : "Reativar como estava";
        BtnAsusServices.IsEnabled = !_asusServicesBusy;
        AsusServicesStatus.Text = message ?? (states.Count == 0
            ? "Nenhum destes serviços está instalado neste notebook."
            : $"{states.Count(s => s.Running)} de {states.Count} rodando agora.");
    }

    private async void AsusServices_Click(object sender, RoutedEventArgs e)
    {
        bool disable = _asusServicesDisable;
        _asusServicesBusy = true;
        BtnAsusServices.IsEnabled = false;
        AsusServicesStatus.Text = disable ? "Desativando..." : "Reativando...";
        string message;
        try
        {
            message = await Task.Run(() =>
            {
                var cfg = Config.Load();
                cfg.EnsureRead();                     // sem o "antes" guardado, não haveria como voltar
                if (disable)
                {
                    var start = AsusServices.Read();
                    var active = start.Where(s => s.Active).ToList();
                    bool finished = false;
                    // Guarda o "antes" primeiro: se algo falhar no meio, "Reativar" ainda sabe como era
                    AsusServices.Remember(active.Where(s => s.StartType != AsusServices.Disabled)
                                                .ToDictionary(s => s.Entry.Name, s => s.StartType));
                    try
                    {
                        AsusServices.Disable();
                        finished = true;
                    }
                    finally
                    {
                        // Se falhou sem mudar nada (o agente não respondeu), o botão continua oferecendo "Desativar"
                        var after = AsusServices.Read();
                        _asusServicesTried = after.Any(s => s.Active) && (finished || !after.SequenceEqual(start));
                    }
                    Log.Info($"Serviços da ASUS desativados: {string.Join(", ", active.Select(s => s.Entry.Name))}");
                    int running = AsusServices.Read().Count(s => s.Running);
                    return running > 0
                        ? $"Desativado, mas ainda há {running} serviço(s) rodando. Reinicie o Windows para terminar."
                        : $"{active.Count} serviço(s) desativado(s). \"Reativar\" volta como estava.";
                }
                var saved = AsusServices.Remembered(cfg);
                _asusServicesTried = true;            // se algum recusar, o botão continua em "Reativar"
                AsusServices.Restore(saved);
                AsusServices.Forget();
                _asusServicesTried = false;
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
        bool oldRunning = !enabled && MacShellHost.OldRunning;
        BtnMacShell.Content = oldRunning ? "Passar para o PerfilCerto" : running ? "Reabrir" : "Abrir";
        BtnMacShell.Visibility = enabled || oldRunning ? Visibility.Visible : Visibility.Collapsed;
        BtnMacShellOff.Content = "Voltar para o MacShell.exe";
        BtnMacShellOff.Visibility = enabled && MacShellHost.OldInstalled ? Visibility.Visible : Visibility.Collapsed;
        BtnMacShell.IsEnabled = BtnMacShellOff.IsEnabled = !_macShellBusy;
        MacShellStatus.Text = message ?? "";
        ShowFeatures(enabled, oldRunning);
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
        var values = MacShellSettings.Read();
        foreach (var choices in MacShellOptionRows.Children.OfType<Grid>().SelectMany(g => g.Children.OfType<Border>()).Select(b => (StackPanel)b.Child))
            foreach (RadioButton rb in choices.Children)
            {
                rb.IsChecked = values.TryGetValue((string)choices.Tag, out var v) && v == (string)rb.Tag;
                rb.IsEnabled = !_macShellBusy;
            }
        bool any = false;
        foreach (var (row, option) in MacShellOptionRows.Children.OfType<Grid>().Zip(MacShellSettings.Options))
        {
            bool useful = option.For.Any(f => MacShellFeatures.Installed(f, enabled));
            row.Visibility = useful ? Visibility.Visible : Visibility.Collapsed;
            any |= useful;
        }
        MacShellOptionsTitle.Visibility = MacShellOptionsNote.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        _macShellOptionsUpdating = false;
    }

    private async void MacShellOption_Checked(object sender, RoutedEventArgs e)
    {
        if (_macShellOptionsUpdating || sender is not RadioButton rb || rb.Parent is not StackPanel choices) return;
        string key = (string)choices.Tag, value = (string)rb.Tag;
        string? exe = Environment.ProcessPath;
        _macShellBusy = true;
        ShowMacShell("Gravando e reabrindo a barra...");
        string message;
        try
        {
            message = await Task.Run(() =>
            {
                MacShellSettings.Write(key, value);
                Log.Info($"Aparência: MacShell {key}={value}");
                if (!Config.Load().MacShell || exe is null) return "Gravado no config.txt. Vale quando a barra abrir de novo.";
                return MacShellHost.Restart(exe) ?? "Gravado; a barra foi reaberta.";
            });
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

    // -- papel de parede -----------------------------------------------------------------
    private void ShowWallpaper(string? message = null)
    {
        string? current = Wallpaper.Current;
        WallpaperState.Text = string.IsNullOrEmpty(current)
            ? "Sem papel de parede (cor sólida)."
            : $"Agora: {System.IO.Path.GetFileName(current)}. A imagem escolhida vale na área de trabalho (preenchendo a tela) e na tela de bloqueio, e fica guardada na pasta do MacShell.";
        bool canRestore = false;
        try { canRestore = Wallpaper.CanRestore; }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            Log.Error("Papel de parede: backup.json sem leitura", ex);
            message ??= $"Não deu para ver se há um papel de parede anterior: {Files.Reason(ex)}. Reabra a aba para tentar de novo.";
        }
        if (message is null && WindowsTweaks.BackupLost)
            message = "O arquivo com o papel de parede de antes (backup.json) está estragado e sem cópia: \"Voltar ao anterior\" não está disponível.";
        BtnWallpaperBack.Visibility = canRestore ? Visibility.Visible : Visibility.Collapsed;
        BtnWallpaper.IsEnabled = BtnWallpaperBack.IsEnabled = !_macShellBusy;
        if (message is not null) WallpaperStatus.Text = message;
    }

    private async void Wallpaper_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Escolher papel de parede",
            Filter = "Imagens|*.jpg;*.jpeg;*.png;*.bmp",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };
        if (dialog.ShowDialog(this) != true) return;
        _macShellBusy = true;
        ShowWallpaper("Aplicando...");
        string message;
        try { message = await ApplyImageWallpaper(dialog.FileName); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Papel de parede", ex);
            message = $"Não foi possível: {ex.Message}";
        }
        _macShellBusy = false;
        ShowMacShell(MacShellStatus.Text);                 // religa também os botões da Barra do Mac
        ShowWallpaper(message);
    }

    private async void WallpaperBack_Click(object sender, RoutedEventArgs e)
    {
        _macShellBusy = true;
        ShowWallpaper("Voltando...");
        string message;
        try { message = await Wallpaper.RestoreAsync() ?? "Papel de parede e tela de bloqueio de antes de volta."; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Papel de parede", ex);
            message = $"Não foi possível: {ex.Message}";
        }
        _macShellBusy = false;
        ShowMacShell(MacShellStatus.Text);                 // religa também os botões da Barra do Mac
        ShowWallpaper(message);
    }

    // -- papel de parede animado (vídeo atrás dos ícones, desenhado pelo MacShell) ------------
    private void ShowVideoWallpaper(string? message = null)
    {
        string? video = MacShellSettings.Video();
        VideoWallState.Text = video is null
            ? "Desligado."
            : MacShellSettings.DescribeVideo(video, System.IO.File.Exists(video), MacShellHost.IsRunning);
        BtnVideoWallOff.Visibility = video is null ? Visibility.Collapsed : Visibility.Visible;
        BtnVideoWall.IsEnabled = BtnVideoWallOff.IsEnabled = !_macShellBusy;
        if (message is not null) VideoWallStatus.Text = message;
    }

    private async void VideoWall_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Escolher vídeo para o papel de parede",
            Filter = "Vídeos|*.mp4;*.m4v;*.mov;*.wmv",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        };
        if (dialog.ShowDialog(this) != true) return;
        await ChangeVideoWallpaper(dialog.FileName);
    }

    private async void VideoWallOff_Click(object sender, RoutedEventArgs e) => await ChangeVideoWallpaper(null);

    private async Task ChangeVideoWallpaper(string? source)
    {
        string? exe = Environment.ProcessPath;
        _macShellBusy = true;
        ShowVideoWallpaper(source is null ? "Desligando..." : "Copiando o vídeo e reabrindo a barra...");
        string message;
        try
        {
            message = await Task.Run(() =>
            {
                if (exe is null) return "Não foi possível: o Windows não disse onde está o PerfilCerto.";
                string? problem = source is null ? MacShellFeatures.Uninstall(exe, MacShellFeatures.Video)
                                                 : MacShellFeatures.Install(exe, MacShellFeatures.Video, source);
                if (problem is not null) return problem;
                Log.Info(source is null ? "Aparência: papel de parede animado desligado" : $"Aparência: papel de parede animado {System.IO.Path.GetFileName(source)}");
                return source is null ? "Desligado." : "Pronto: o vídeo aparece em instantes atrás dos ícones (com um jogo aberto, só depois dele).";
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Papel de parede animado", ex);
            message = $"Não foi possível: {ex.Message}";
        }
        await Task.Delay(1500);
        _macShellBusy = false;
        ShowMacShell();
        ShowVideoWallpaper(message);
    }

    // -- ajustes do Windows (do instalador do MacShell) -------------------------------------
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
            else state.ToolTip = "Sem valor de antes guardado: para desfazer, use as Configurações do Windows.";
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
        ShowWindowsTweaks(undo ? "Desfazendo..." : "Aplicando...");
        string message;
        try
        {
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
                return MacShellHost.StartIfEnabled(exe, true) ?? "Barra reaberta.";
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
