using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using PerfilCerto.Core;

namespace PerfilCerto.App.UI;

/// <summary>O botão do perfil no cabeçalho: mostra o perfil em uso e troca de qualquer aba.</summary>
public partial class MainWindow
{
    /// <summary>
    /// Se a janela já basta para mostrar o resultado da troca, sem balão: a aba Perfis à vista, ou as trocas
    /// seguidas que a própria pontuação faz.
    /// </summary>
    public bool ShowsSwitchResult => IsVisible && WindowState != WindowState.Minimized
                                     && (PageProfiles.Visibility == Visibility.Visible || _app.Benchmarking);

    private void ShowProfileChip(Config cfg)
    {
        string? active = cfg.ActiveProfile;
        ChipProfile.Content = _switching is string next ? $"Aplicando {ProfileNames.Display(next)}..."
            : active is null ? "Escolher perfil  ▾"
            : $"Perfil {ProfileNames.Label(active, active == ProfileNames.Manual ? Config.SourcePerfilCerto : cfg.Source)}  ▾";
        ChipProfile.IsEnabled = _switching is null;
    }

    private void ChipProfile_Click(object sender, RoutedEventArgs e)
    {
        var cfg = Config.Load();
        bool free = !_app.TestRunning && !_app.Profiles.Switching;
        var menu = new ContextMenu
        {
            PlacementTarget = ChipProfile, Placement = PlacementMode.Bottom, VerticalOffset = 4,
            LayoutTransform = Root.LayoutTransform,                 // o menu abre fora da janela: acompanha o tamanho do texto
        };
        if (_app.TestRunning)
            menu.Items.Add(new MenuItem { Header = "Espere o teste ou a atualização terminar", IsEnabled = false });
        foreach (string name in ProfileNames.All)
        {
            if (name == ProfileNames.Manual && cfg.Manual is null) continue;
            var item = new MenuItem
            {
                Header = ProfileNames.Display(name), IsChecked = name == cfg.ActiveProfile,
                IsEnabled = free && cfg.CanChoose(name) && TestedModel.CanApply(name, cfg.Source),
            };
            item.Click += (_, _) => _app.SwitchProfile(name);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var details = new MenuItem { Header = "Ver os perfis" };
        details.Click += (_, _) => NavProfiles.IsChecked = true;
        menu.Items.Add(details);
        menu.IsOpen = true;
    }
}
