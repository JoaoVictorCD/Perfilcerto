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
        BtnAsusServices.IsEnabled = !_asusServicesBusy;       // antes de ler: se a leitura falhar, o botão não fica preso
        if (message is not null) AsusServicesStatus.Text = message;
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
}
