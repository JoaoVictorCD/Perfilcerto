using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PerfilCerto.Core;
using PerfilCerto.Hardware;

namespace PerfilCerto.App.UI;

/// <summary>Personalização, parte Luzes: o que o Windows controla e o atalho para a tela dele. Não muda nada.</summary>
public partial class MainWindow
{
    private int _lightsLoad;             // só a leitura mais recente escreve na tela

    private async void ShowLights()
    {
        int load = ++_lightsLoad;
        LightRows.Children.Clear();
        BtnLights.IsEnabled = Lights.Supported;
        if (!Lights.Supported)
        {
            LightsStatus.Text = "Este Windows não tem a Iluminação Dinâmica: ela chegou ao Windows 11 22H2.";
            return;
        }
        LightsStatus.Text = "Procurando aparelhos com luz...";
        try
        {
            var (enabled, devices) = await Task.Run(async () => (Lights.Enabled(), await Lights.ListAsync()));
            if (load != _lightsLoad) return;
            foreach (var d in devices) LightRows.Children.Add(LightRow(d.Name, Lights.Describe(enabled, d)));
            LightsStatus.Text = devices.Count == 0
                ? "O Windows não encontrou teclado, mouse ou outro aparelho compatível com a Iluminação Dinâmica."
                : enabled switch
                {
                    true => "",
                    false => "A opção geral da Iluminação Dinâmica está desligada; a luz pode estar com o programa do fabricante ou com o próprio aparelho.",
                    null => "O Windows não informou o estado. Se a tela de luzes não abrir, instale as atualizações do Windows.",
                };
        }
        catch (Exception ex)             // borda: evento da tela; o Windows pode recusar a busca de várias formas
        {
            Log.Error("Luzes: não deu para listar os aparelhos", ex);
            if (load != _lightsLoad) return;
            LightsStatus.Text = $"Não deu para listar os aparelhos: {WhyNotListed(ex)}. " +
                                "Clique em Atualizar para tentar de novo.";
        }
    }

    private static string WhyNotListed(Exception ex) => ex switch
    {
        TimeoutException => "o Windows não respondeu a tempo",
        UnauthorizedAccessException or System.Security.SecurityException => "o Windows negou o acesso à lista",
        _ => $"o Windows devolveu o erro 0x{ex.HResult:X8}",
    };

    private Grid LightRow(string name, string state)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        var title = new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap, Style = (Style)FindResource("Note") };
        title.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        var text = new TextBlock { Text = state, FontFamily = (FontFamily)FindResource("Mono"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Dim");
        Grid.SetColumn(text, 1);
        row.Children.Add(title);
        row.Children.Add(text);
        return row;
    }

    private void LightsRefresh_Click(object sender, RoutedEventArgs e) => ShowLights();

    private void LightsOpen_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(Lights.SettingsPage) { UseShellExecute = true })?.Dispose(); }
        catch (Win32Exception ex)
        {
            Log.Error("Luzes: a tela do Windows não abriu", ex);
            LightsStatus.Text = $"A tela do Windows não abriu: {Files.Reason(ex)}. Abra Configurações > Personalização > Iluminação Dinâmica.";
        }
    }
}
