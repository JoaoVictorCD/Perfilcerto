using System;
using System.Windows;
using System.Windows.Controls;

namespace PerfilCerto.App.UI;

/// <summary>
/// Aba Personalização, dividida em partes: só a parte aberta aparece e só ela lê o que precisa
/// (as miniaturas da galeria, por exemplo, só são feitas em Papel de parede).
/// </summary>
public partial class MainWindow
{
    private void SettingsPart_Checked(object sender, RoutedEventArgs e)
    {
        if (PartAsus is null) return;   // ainda montando a janela
        OpenSettingsPart();
    }

    /// <summary>Ao abrir a aba, as mensagens da visita anterior somem, menos as de uma operação que ainda está rodando.</summary>
    private void OpenSettings()
    {
        if (!_macShellBusy) MacShellStatus.Text = GalleryStatus.Text = PartFeatures.Message = "";
        if (!_asusServicesBusy) AsusServicesStatus.Text = "";
        OpenSettingsPart();
    }

    /// <summary>A mensagem que já estava na parte, para um erro não sumir só por trocar de parte.</summary>
    private static string? Kept(TextBlock status) => status.Text.Length > 0 ? status.Text : null;

    /// <summary>Mostra a parte escolhida e lê de novo o estado dela.</summary>
    private void OpenSettingsPart()
    {
        var parts = new (RadioButton Tab, FrameworkElement Part, Action Load)[]
        {
            (TabFeatures, PartFeatures, () => ShowFeatures()),
            (TabLook, PartLook, () => ShowAppearance(Appearance.Load())),
            (TabMacBar, PartMacBar, () => ShowMacShell(Kept(MacShellStatus))),
            (TabWallpaper, PartWallpaper, () => { ShowWallpaper(); ShowVideoWallpaper(); LoadGallery(Kept(GalleryStatus)); }),
            (TabWindows, PartWindows, () => ShowWindowsTweaks()),
            (TabLights, PartLights, ShowLights),
            (TabGame, PartGame, () => ShowGameScreen()),
            (TabAsus, PartAsus, () => ShowAsusServices(Kept(AsusServicesStatus))),
        };
        foreach (var (tab, part, load) in parts)
        {
            bool open = tab.IsChecked == true;
            part.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            if (open) load();
        }
    }
}
