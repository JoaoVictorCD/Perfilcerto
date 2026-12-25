using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using PerfilCerto.Core;

namespace PerfilCerto.App.UI;

/// <summary>Estilo Mac: um cartão por função, com Instalar ou Desinstalar, e a memória em uso agora.</summary>
public partial class MainWindow
{
    private void ShowFeatures(bool enabled, bool oldRunning)
    {
        if (FeatureRows.Children.Count == 0)
            foreach (var feature in MacShellFeatures.All) FeatureRows.Children.Add(FeatureRow(feature));
        foreach (var button in FeatureRows.Children.OfType<Grid>().SelectMany(g => g.Children.OfType<Button>()))
        {
            bool installed = MacShellFeatures.Installed((string)button.Tag, enabled);
            button.Content = installed ? "Desinstalar" : "Instalar";
            button.Style = (Style)FindResource(installed ? "Btn" : "BtnPrimary");
            button.IsEnabled = !_macShellBusy && !oldRunning;      // com o MacShell.exe antigo aberto, primeiro passar para cá
        }
        _ = ShowMacShellMemory(enabled);
    }

    private Grid FeatureRow(MacShellFeatures.Feature feature)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { Text = feature.Name, FontSize = 14, FontWeight = FontWeights.SemiBold };
        name.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        text.Children.Add(name);
        text.Children.Add(new TextBlock { Text = feature.What, Style = (Style)FindResource("Note") });
        var button = new Button { Tag = feature.Key, MinWidth = 110, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetHelpText(button, feature.Name);
        button.Click += Feature_Click;
        Grid.SetColumn(button, 1);
        row.Children.Add(text);
        row.Children.Add(button);
        return row;
    }

    private async Task ShowMacShellMemory(bool enabled)
    {
        if (!enabled)
        {
            MacShellMemory.Text = "";
            return;
        }
        var (bar, video) = await Task.Run(MacShellHost.MemoryInUse);
        MacShellMemory.Text = MacShellHost.DescribeMemory(bar, video);
    }

    private async void Feature_Click(object sender, RoutedEventArgs e)
    {
        if (_macShellBusy || sender is not Button { Tag: string key } || Environment.ProcessPath is not string exe) return;
        bool installed = MacShellFeatures.Installed(key, Config.Load().MacShell);
        if (key == MacShellFeatures.Video && !installed)
        {
            VideoWall_Click(sender, e);                 // instalar o papel animado é escolher o vídeo
            return;
        }
        string name = MacShellFeatures.All.First(f => f.Key == key).Name;
        _macShellBusy = true;
        ShowMacShell(installed ? $"Desinstalando: {name}..." : $"Instalando: {name}...");
        string message;
        try
        {
            string? problem = await Task.Run(() => installed ? MacShellFeatures.Uninstall(exe, key) : MacShellFeatures.Install(exe, key));
            message = problem ?? (installed ? $"{name}: desinstalado. As suas escolhas ficaram guardadas." : $"{name}: instalado.");
            if (problem is null) Log.Info($"Estilo Mac: {name} {(installed ? "desinstalado" : "instalado")}");
            if (problem is null && installed && key == MacShellFeatures.Video) message = $"{name}: desinstalado. {await OfferVideoCopies()}";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Estilo Mac", ex);
            message = $"Não foi possível: {ex.Message}";
        }
        await Task.Delay(1500);              // a barra leva um instante para pegar a trava de instância
        _macShellBusy = false;
        ShowMacShell(message);
    }

    /// <summary>As cópias dos vídeos ocupam disco: pergunta antes de mandar para a Lixeira.</summary>
    private async Task<string> OfferVideoCopies()
    {
        var copies = await Task.Run(() => VideoCopies.List());
        if (copies.Length == 0) return "";
        double mb = copies.Sum(f => f.Length) / (1024.0 * 1024);
        string list = string.Join("\n", copies.Take(8).Select(f => f.Name)) + (copies.Length > 8 ? $"\ne mais {copies.Length - 8}" : "");
        var answer = MessageBox.Show(this, $"A pasta papeis-animados do MacShell tem vídeos que ocupam {mb:N0} MB:\n\n{list}\n\n" +
            "Mandar esses vídeos para a Lixeira? Se algum não couber nela, o Windows o apaga de vez. " +
            "Vai tudo o que está nessa lista: se algum vídeo só existe nessa pasta, guarde uma cópia antes.",
            "PerfilCerto", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return "As cópias dos vídeos continuam na pasta do MacShell.";
        int left = await Task.Run(() => VideoCopies.Recycle());
        return left == 0 ? "As cópias dos vídeos foram para a Lixeira."
                         : $"{left} de {copies.Length} cópias não foram para a Lixeira. Feche programas que usem os vídeos e apague pela pasta papeis-animados do MacShell.";
    }
}
