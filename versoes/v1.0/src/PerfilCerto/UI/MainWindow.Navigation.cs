using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace PerfilCerto.App.UI;

/// <summary>As abas: atalhos do teclado e o aviso de teste em andamento, visível de qualquer uma.</summary>
public partial class MainWindow
{
    /// <summary>Na ordem do menu: o atalho Ctrl+1 abre a primeira.</summary>
    private RadioButton[] NavItems =>
        new[] { NavMonitor, NavProfiles, NavOpt, NavBench, NavDiag, NavBattery, NavDrivers, NavSettings, NavAbout };

    private string CurrentPage() => NavItems.FirstOrDefault(n => n.IsChecked == true)?.Content?.ToString() ?? "?";

    public void OpenBattery() => NavBattery.IsChecked = true;

    private void ShowShortcutTips()
    {
        for (int i = 0; i < NavItems.Length; i++) NavItems[i].ToolTip = $"Ctrl+{i + 1}";
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        // Só Ctrl sozinho: AltGr chega como Ctrl+Alt e serve para digitar.
        int index = Keyboard.Modifiers != ModifierKeys.Control ? -1
            : e.Key is >= Key.D1 and <= Key.D9 ? e.Key - Key.D1
            : e.Key is >= Key.NumPad1 and <= Key.NumPad9 ? e.Key - Key.NumPad1 : -1;
        if (index >= 0 && index < NavItems.Length)
        {
            NavItems[index].IsChecked = true;
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    /// <summary>O teste que está rodando: a aba dele, o nome e em que passo está.</summary>
    private (RadioButton Tab, string Title, string Step)? RunningTest() =>
        _app.Optimizing ? (NavOpt, "Otimização rodando", _optStatus)
        : _app.Benchmarking && _stressRunning ? (NavBench, "Teste de estresse rodando", StressStatus.Text)
        : _app.Benchmarking ? (NavBench, "Pontuação 3D rodando", BenchStatus.Text)
        : _app.Diagnosing ? (NavDiag, "Diagnóstico rodando", DiagSummary.Text)
        : null;

    /// <summary>Na própria aba do teste o andamento já aparece: o aviso fica para as outras.</summary>
    private void ShowRunningTest()
    {
        if (RunningTest() is not var (tab, title, step) || tab.IsChecked == true)
        {
            TestBox.Visibility = Visibility.Collapsed;
            return;
        }
        TestBox.Visibility = Visibility.Visible;
        TestTitle.Text = title;
        TestStep.Text = step;
        TestBox.ToolTip = step;
    }

    private void TestBox_Click(object sender, RoutedEventArgs e)
    {
        if (RunningTest() is var (tab, _, _)) tab.IsChecked = true;
    }
}
