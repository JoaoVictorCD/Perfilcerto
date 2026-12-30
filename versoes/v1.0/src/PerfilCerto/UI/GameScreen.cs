using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using PerfilCerto.Core;
using Screen = System.Windows.Forms.Screen;

namespace PerfilCerto.App.UI;

/// <summary>
/// A tela do jogo: texto colorido num canto, no estilo do MSI Afterburner. É uma janela comum por cima: não
/// entra no jogo, não pega o foco e o clique passa por ela.
/// </summary>
internal sealed class GameScreen : Window
{
    private const int ValueColumns = 4;
    private const double GraphHeight = 40, GraphWidth = 280;

    private static readonly Dictionary<GameRowKind, Brush> Colors = new()
    {
        [GameRowKind.Gpu] = Solid(0x97, 0xC4, 0x59), [GameRowKind.Cpu] = Solid(0x85, 0xB7, 0xEB),
        [GameRowKind.Fps] = Solid(0xEF, 0x9F, 0x27), [GameRowKind.Limit] = Solid(0xF0, 0x95, 0x95),
    };
    private static readonly Brush Text = Solid(0xEF, 0xEF, 0xEF);

    private readonly Grid _rows = new();
    private readonly Polyline _graph = new() { StrokeThickness = 1.5, Width = GraphWidth, Height = GraphHeight, Margin = new Thickness(0, 4, 0, 0),
                                              HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Border _box = new() { Padding = new Thickness(12, 8, 12, 8) };
    private GameScreenOptions _options;
    private Screen _screen = Screen.PrimaryScreen!;
    private string _shape = "";

    public GameScreen(GameScreenOptions options, FontFamily font)
    {
        _options = options;
        Title = "PerfilCerto - tela do jogo";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;                 // o que faz a janela ser "em camadas"
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowInTaskbar = ShowActivated = Focusable = IsHitTestVisible = false;
        Topmost = true;
        FontFamily = font;
        _graph.Stroke = Colors[GameRowKind.Fps];
        for (int i = 0; i <= ValueColumns; i++) _rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _box.Child = new StackPanel { Children = { _rows, _graph } };
        Content = _box;
        SourceInitialized += (_, _) => GameWindowNative.MakeOverlay(Handle);
        SizeChanged += (_, _) => Place();
        Apply(options);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Place();
    }

    private IntPtr Handle => new WindowInteropHelper(this).Handle;

    public void Apply(GameScreenOptions options)
    {
        _options = options;
        FontSize = double.Parse(options[GameScreenOptions.Size], System.Globalization.CultureInfo.InvariantCulture);
        _box.Background = options.On(GameScreenOptions.Background) ? Solid(0, 0, 0, 0x99) : Brushes.Transparent;
        _shape = "";                               // refaz as linhas
        Place();
    }

    public void MoveTo(Screen screen)
    {
        _screen = screen;
        Place();
    }

    /// <summary>Em pixels da tela, e não em unidades do WPF: os monitores podem ter escalas diferentes.</summary>
    private void Place()
    {
        if (Handle == IntPtr.Zero) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        int width = (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX), height = (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY);
        var b = _screen.Bounds;
        var (x, y) = GameScreenLayout.Position((b.Left, b.Top, b.Right, b.Bottom), width, height, _options[GameScreenOptions.Corner]);
        GameWindowNative.PlaceOnTop(Handle, x, y);
    }

    public void Update(IReadOnlyList<GameRow> rows, IReadOnlyList<double> recentMs)
    {
        string shape = string.Join("|", rows.Select(r => r.Label + r.Cells.Length));
        if (shape != _shape) Build(rows);
        _shape = shape;
        int i = 0;
        foreach (var cell in rows.SelectMany(r => r.Cells.Prepend(r.Label)))
            ((TextBlock)_rows.Children[i++]).Text = cell;
        _graph.Visibility = _options.On(GameScreenOptions.Graph) && recentMs.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (_graph.Visibility != Visibility.Visible) return;
        var points = new PointCollection(GameScreenLayout.Graph(recentMs, GraphWidth, GraphHeight).Select(p => new Point(p.X, p.Y)));
        points.Freeze();
        _graph.Points = points;
    }

    private void Build(IReadOnlyList<GameRow> rows)
    {
        _rows.Children.Clear();
        _rows.RowDefinitions.Clear();
        for (int r = 0; r < rows.Count; r++)
        {
            _rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            bool fps = rows[r].Label == "FPS";
            Add(r, 0, 1, Colors[rows[r].Kind], false);
            for (int c = 0; c < rows[r].Cells.Length; c++)
                Add(r, c + 1, rows[r].Cells.Length == 1 ? ValueColumns : 1, fps ? Colors[GameRowKind.Fps] : Text, fps);
        }
    }

    private void Add(int row, int column, int span, Brush color, bool big)
    {
        var text = new TextBlock
        {
            Foreground = color, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = column > 0 && span == 1 ? TextAlignment.Right : TextAlignment.Left,
            // Largura reservada: sem ela a janela mudaria de tamanho a cada troca de 99 para 100
            MinWidth = column == 0 ? FontSize * 4.6 : span > 1 ? 0 : FontSize * (column == ValueColumns ? 4.6 : 3),
        };
        if (big) text.FontSize = FontSize * 1.6;
        if (column == 0 || big) text.FontWeight = FontWeights.SemiBold;
        Grid.SetRow(text, row);
        Grid.SetColumn(text, column);
        Grid.SetColumnSpan(text, span);
        _rows.Children.Add(text);
    }

    private static SolidColorBrush Solid(byte r, byte g, byte b, byte a = 0xFF)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }
}
