using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Media;
using PerfilCerto.Core;

namespace PerfilCerto.App.UI;

/// <summary>
/// O aviso antes de ativar o estilo Mac com a barra de tarefas fora do topo. Não muda nada no Windows:
/// ShowDialog devolve true quando é para ativar.
/// </summary>
public partial class TaskbarNotice : Window
{
    private readonly Func<WindowsTaskbar.Edge?>? _read;
    private readonly Action _openSettings;
    private readonly Appearance _appearance;

    public TaskbarNotice(Appearance appearance, Func<WindowsTaskbar.Edge?>? read = null, Action? openSettings = null)
    {
        InitializeComponent();
        _appearance = appearance;
        _read = read;
        _openSettings = openSettings ?? OpenSettings;
        if (appearance.Scale == 1.0) return;
        Root.LayoutTransform = new ScaleTransform(appearance.Scale, appearance.Scale);
        Width *= appearance.Scale;                      // o texto maior não quebra mais linhas que o normal
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _appearance.ApplyTitleBar(this);
    }

    private static void OpenSettings() =>
        Process.Start(new ProcessStartInfo(WindowsTaskbar.SettingsPage) { UseShellExecute = true })?.Dispose();

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        try { _openSettings(); }
        catch (Win32Exception ex)
        {
            Log.Error("Estilo Mac: as Configurações do Windows não abriram", ex);
            Say($"As Configurações não abriram: {Files.Reason(ex)}. Abra pelo menu Iniciar e siga o caminho acima.");
        }
    }

    private async void Done_Click(object sender, RoutedEventArgs e)
    {
        bool keyboard = BtnDone.IsKeyboardFocused;       // desligar o botão tira o foco dele
        BtnDone.IsEnabled = false;
        try
        {
            var edge = await WindowsTaskbar.ReadAsync(_read);
            if (!IsVisible) return;                     // cancelado durante a leitura
            if (edge == WindowsTaskbar.Edge.Top)
            {
                DialogResult = true;
                return;
            }
            BtnAnyway.Visibility = Visibility.Visible;
            Say(WindowsTaskbar.NotOnTop(edge));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Estilo Mac: posição da barra de tarefas", ex);
            BtnAnyway.Visibility = Visibility.Visible;
            Say(WindowsTaskbar.NotOnTop(null));
        }
        finally
        {
            BtnDone.IsEnabled = true;
            if (keyboard) BtnDone.Focus();
        }
    }

    private void Anyway_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Say(string message)
    {
        Status.Text = message;
        Status.Visibility = Visibility.Visible;
        if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(Status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
