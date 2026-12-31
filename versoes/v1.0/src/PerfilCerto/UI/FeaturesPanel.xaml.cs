using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using PerfilCerto.Core;

namespace PerfilCerto.App.UI;

/// <summary>Os cartões de Personalização, parte Recursos. Só desenha e avisa o clique: quem instala é a janela.</summary>
public partial class FeaturesPanel : UserControl
{
    /// <summary>Como está uma função agora. Locked = o motivo de o botão estar desligado, ou null.</summary>
    public readonly record struct State(bool Installed, string? Locked = null);

    // Abaixo desta largura, dois cartões lado a lado cortariam os botões.
    private const double TwoColumnsWidth = 620;
    // Instalar vira Desinstalar no mesmo lugar: o segundo clique de um clique duplo desfaria o primeiro.
    private const int ClickPauseMs = 700;

    private static readonly Dictionary<string, string> Drawings = new()
    {
        [MacShellFeatures.Bar] = "M1.5,2.5 H14.5 V13.5 H1.5 Z M1.5,5 H14.5 M4.5,11.3 H11.5",
        [MacShellFeatures.Widgets] = "M2,14 H14 M4,14 V9 M8,14 V3 M12,14 V6",
        [MacShellFeatures.Video] = "M1.5,3 H14.5 V13 H1.5 Z M6.5,5.7 L10.5,8 L6.5,10.3 Z",
        [FeatureCatalog.Game] = "M1.5,2.5 H14.5 V11.5 H1.5 Z M5,14 H11 M3.5,4.8 H7 M3.5,7 H6",
    };

    private IReadOnlyDictionary<string, State> _states = new Dictionary<string, State>();
    private string? _problem;
    private string _filter = FeatureCatalog.AllCards;
    private long _lastInstallMs = long.MinValue / 2;
    private (string Key, bool Options)? _focus;         // o botão que deve receber o foco de volta

    /// <summary>A função e se o cartão a mostrava instalada: o clique vale pelo que estava escrito no botão.</summary>
    public event Action<string, bool>? InstallClicked;
    public event Action<string>? OptionsClicked;

    public FeaturesPanel()
    {
        InitializeComponent();
        foreach (string filter in FeatureCatalog.Filters)
        {
            var rb = new RadioButton { Content = filter, GroupName = "recursos", IsChecked = filter == _filter };
            rb.SetResourceReference(StyleProperty, "Seg");
            rb.Checked += (_, _) =>
            {
                _filter = filter;
                Draw();
            };
            FilterRow.Children.Add(rb);
        }
        SizeChanged += (_, e) => Cards.Columns = e.NewSize.Width < TwoColumnsWidth ? 1 : 2;
    }

    /// <summary>A última mensagem mostrada; vazia = nenhuma.</summary>
    public string Message
    {
        get => Status.Text;
        set
        {
            if (Status.Text == value) return;
            Status.Text = value;
            Status.Visibility = value.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowLocked();
            if (value.Length > 0 && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
                UIElementAutomationPeer.CreatePeerForElement(Status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    /// <param name="problem">Por que a situação mostrada pode estar errada, ou null.</param>
    public void Show(IReadOnlyDictionary<string, State> states, string? problem = null)
    {
        _states = states;
        _problem = problem;
        ShowLocked();
        Draw();
    }

    /// <summary>O problema de leitura ou, sem ele, por que os botões estão desligados (com uma mensagem na tela, ela já explica).</summary>
    private void ShowLocked()
    {
        string? why = _problem ?? (Status.Text.Length > 0 ? null : _states.Values.Select(s => s.Locked).FirstOrDefault(l => l is not null));
        LockedNote.Text = why ?? "";
        LockedNote.Visibility = why is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Install(string key, bool shownInstalled)
    {
        long now = Environment.TickCount64;
        bool again = now - _lastInstallMs < ClickPauseMs;
        _lastInstallMs = now;
        if (!again) InstallClicked?.Invoke(key, shownInstalled);
    }

    private State StateOf(string key) => _states.TryGetValue(key, out var s) ? s : default;

    private void Search_TextChanged(object sender, TextChangedEventArgs e) => Draw();

    private void Draw()
    {
        // Refazer os cartões tira o foco do teclado: ele volta para o mesmo botão assim que este estiver ligado,
        // a não ser que a pessoa já esteja em outro botão ou digitando.
        if (Keyboard.FocusedElement is Button { Tag: (string key, bool options) }) _focus = (key, options);
        else if (Keyboard.FocusedElement is ButtonBase or TextBoxBase) _focus = null;
        Cards.Children.Clear();
        foreach (var card in FeatureCatalog.Find(_filter, Search.Text, k => StateOf(k).Installed))
            Cards.Children.Add(CardView(card, StateOf(card.Key)));
        Nothing.Visibility = Cards.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private Border CardView(FeatureCatalog.Card card, State state)
    {
        var icon = new Path { Data = Geometry.Parse(Drawings[card.Key]), Width = 20, Height = 20, Stretch = Stretch.Uniform, StrokeThickness = 1.5 };
        icon.SetResourceReference(Shape.StrokeProperty, "Accent");
        var name = new TextBlock
        {
            Text = card.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(10, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        name.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        var on = new TextBlock { Text = state.Installed ? "Instalado" : "", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        on.SetResourceReference(TextBlock.ForegroundProperty, "Ok");
        var head = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        DockPanel.SetDock(on, Dock.Right);
        head.Children.Add(icon);
        head.Children.Add(on);
        head.Children.Add(name);

        var what = new TextBlock { Text = card.What, Margin = new Thickness(0, 10, 0, 12) };
        what.SetResourceReference(StyleProperty, "Note");

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        if (state.Installed)
            buttons.Children.Add(CardButton("Opções", "Btn", card, new Thickness(0, 0, 8, 0), () => OptionsClicked?.Invoke(card.Key)));
        var install = CardButton(state.Installed ? "Desinstalar" : "Instalar", state.Installed ? "Btn" : "BtnPrimary", card,
                                 new Thickness(0), () => Install(card.Key, state.Installed));
        install.IsEnabled = state.Locked is null;
        install.ToolTip = state.Locked;
        ToolTipService.SetShowOnDisabled(install, true);
        buttons.Children.Add(install);

        var body = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        body.Children.Add(head);
        body.Children.Add(buttons);
        body.Children.Add(what);
        var box = new Border { Child = body, Padding = new Thickness(14), Margin = new Thickness(0, 0, 14, 14), BorderThickness = new Thickness(1) };
        box.SetResourceReference(Border.BackgroundProperty, "Panel");
        box.SetResourceReference(Border.BorderBrushProperty, state.Installed ? "Ok" : "Line2");
        box.SetResourceReference(Border.CornerRadiusProperty, "PanelRadius");
        return box;
    }

    private Button CardButton(string text, string style, FeatureCatalog.Card card, Thickness margin, Action click)
    {
        // A marca não usa o texto: Instalar vira Desinstalar no mesmo lugar, e o foco tem de continuar nele.
        var tag = (card.Key, Options: text == "Opções");
        var button = new Button { Content = text, Margin = margin, Tag = tag };
        button.SetResourceReference(StyleProperty, style);
        AutomationProperties.SetName(button, $"{text}: {card.Name}");
        button.Click += (_, _) => click();
        if (tag == _focus) button.Loaded += (_, _) => button.Focus();
        return button;
    }
}
