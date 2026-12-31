using System.Linq;
using System.Windows;
using System.Windows.Controls;
using PerfilCerto.Core;

namespace PerfilCerto.App.UI;

/// <summary>Personalização, parte Jogo: liga a tela do jogo e escolhe o que ela mostra. Cada mudança vale na hora.</summary>
public partial class MainWindow
{
    private bool _gameScreenUpdating;

    private void ShowGameScreen(string? message = null)
    {
        _gameScreenUpdating = true;
        if (GameScreenRows.Children.Count == 0)
            foreach (var option in GameScreenOptions.All) GameScreenRows.Children.Add(GameScreenRow(option));
        var options = GameScreenOptions.Read(Config.Load());
        foreach (var rb in GameScreenRows.Children.OfType<Grid>().SelectMany(g => g.Children.OfType<Border>())
                                         .SelectMany(b => ((StackPanel)b.Child).Children.OfType<RadioButton>()))
        {
            var (key, value) = ((string, string))rb.Tag;
            rb.IsChecked = options[key] == value;
            rb.IsEnabled = key == GameScreenOptions.Enabled || options.On(GameScreenOptions.Enabled);
        }
        _gameScreenUpdating = false;
        GameScreenStatus.Text = message ?? _app.GameScreenProblem ?? "";
    }

    private Grid GameScreenRow(GameScreenOptions.Option option)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock
        {
            Text = option.Label, Style = (Style)FindResource("Label"), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
        });
        var choices = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (value, name) in option.Choices)
        {
            var rb = new RadioButton { Content = name, Tag = (option.Key, value), GroupName = "jogo-" + option.Key, Style = (Style)FindResource("Seg") };
            AutomationProperties_SetName(rb, $"{option.Label}: {name}");
            rb.Checked += GameScreenOption_Checked;
            choices.Children.Add(rb);
        }
        var group = new Border { Style = (Style)FindResource("SegGroup"), Child = choices };
        Grid.SetColumn(group, 1);
        row.Children.Add(group);
        return row;
    }

    private void GameScreenOption_Checked(object sender, RoutedEventArgs e)
    {
        if (_gameScreenUpdating || sender is not RadioButton { Tag: (string key, string value) }) return;
        var cfg = Config.Load();
        GameScreenOptions.Write(cfg, key, value);
        if (cfg.TrySave() is string problem)
        {
            ShowGameScreen(problem);               // os botões voltam ao que está valendo
            return;
        }
        Log.Info($"Tela do jogo: {key}={value}");
        PartFeatures.Message = "";                 // a de Recursos falaria do estado anterior
        _app.ApplyGameScreen();
        ShowGameScreen();
    }
}
