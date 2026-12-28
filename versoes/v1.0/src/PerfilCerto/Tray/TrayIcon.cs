using System;
using System.Windows.Forms;
using PerfilCerto.Core;

namespace PerfilCerto.App.Tray;

/// <summary>Ícone perto do relógio, com o seletor de perfis no menu.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly App _app;
    private readonly NotifyIcon _icon;
    private Action? _balloonClick;       // o que o balão mais recente faz ao ser clicado; null = nada

    /// <summary>Quando saiu o último aviso (UTC).</summary>
    public DateTime NotifiedAt { get; private set; } = DateTime.MinValue;

    public bool MenuOpen => _icon.ContextMenuStrip is { Visible: true };

    public TrayIcon(App app)
    {
        _app = app;
        _icon = new NotifyIcon
        {
            Icon = AppIcon.ForTray(),
            Text = "PerfilCerto",
            Visible = true,
            ContextMenuStrip = new ContextMenuStrip(),
        };
        _icon.ContextMenuStrip.Opening += (_, _) => BuildMenu();
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) _app.ShowMainWindow();
        };
        _icon.BalloonTipClicked += (_, _) => _balloonClick?.Invoke();
        BuildMenu();
        Refresh();
    }

    private void BuildMenu()
    {
        var menu = _icon.ContextMenuStrip!;
        menu.Items.Clear();
        var cfg = Config.Load();
        bool factory = cfg.Source == Config.SourceFactory;
        bool switching = _app.Profiles.Switching;
        menu.Items.Add(new ToolStripMenuItem("PerfilCerto" + (factory ? " · fábrica ASUS" : "")) { Enabled = false });
        menu.Items.Add(new ToolStripSeparator());
        foreach (var name in ProfileNames.All)
        {
            if (name == ProfileNames.Manual && cfg.Manual is null) continue;      // sem editor aqui, seria uma opção morta
            var item = new ToolStripMenuItem(ProfileNames.Display(name))
            {
                Checked = name == cfg.ActiveProfile,
                Enabled = cfg.CanChoose(name) && !switching,
            };
            string n = name;
            item.Click += (_, _) => _app.SwitchProfile(n);
            menu.Items.Add(item);
        }
        menu.Items.Add(new ToolStripSeparator());
        var own = new ToolStripMenuItem("Perfis do PerfilCerto") { Checked = !factory, Enabled = !switching };
        own.Click += (_, _) => _app.SetSource(Config.SourcePerfilCerto);
        var fab = new ToolStripMenuItem("Perfis de fábrica (ASUS)") { Checked = factory, Enabled = !switching };
        fab.Click += (_, _) => _app.SetSource(Config.SourceFactory);
        menu.Items.Add(own);
        menu.Items.Add(fab);
        menu.Items.Add(new ToolStripSeparator());
        // Também pela bandeja: se um dia a janela não abrir, ainda dá para instalar a correção.
        if (_app.AvailableUpdate is { } update)
        {
            var install = new ToolStripMenuItem($"Instalar a versão {update.Version}") { Enabled = !_app.TestRunning && !switching };
            install.Click += async (_, _) =>
            {
                Notify("PerfilCerto", $"Baixando a versão {update.Version}...");
                string? error = await _app.InstallUpdate(new Progress<double>(_ => { }));
                if (error is null) return;
                Notify("PerfilCerto - atualização", error);
                _app.Window?.RefreshUpdate();          // a janela pode estar dizendo que a atualização segue em andamento
            };
            menu.Items.Add(install);
        }
        var open = new ToolStripMenuItem("Abrir PerfilCerto");
        open.Click += (_, _) => _app.ShowMainWindow();
        var exit = new ToolStripMenuItem("Sair");
        exit.Click += (_, _) => _app.ExitApp();
        menu.Items.Add(open);
        menu.Items.Add(exit);
    }

    public void Refresh(bool switching = false)
    {
        var cfg = Config.Load();
        string active = cfg.ActiveProfile is string a ? ProfileNames.Display(a) : "sem perfil";
        string text = $"PerfilCerto - {active}"
                      + (cfg.Source == Config.SourceFactory && cfg.ActiveProfile != ProfileNames.Manual ? " (fábrica)" : "")
                      + (switching ? " (aplicando...)" : "");
        _icon.Text = text.Length > 63 ? text[..63] : text;
    }

    public void NotifyWarnings(SwitchResult r)
    {
        if (r.Warnings.Count == 0 || (_app.Window?.ShowsSwitchResult ?? false)) return;
        _balloonClick = null;
        NotifiedAt = DateTime.UtcNow;
        _icon.ShowBalloonTip(6000, $"PerfilCerto - {ProfileNames.Display(r.Profile)}",
                             Short(string.Join(" ", r.Warnings)), ToolTipIcon.Warning);
    }

    public void Notify(string title, string text, Action? onClick = null)
    {
        _balloonClick = onClick;
        NotifiedAt = DateTime.UtcNow;
        _icon.ShowBalloonTip(8000, title, Short(text), ToolTipIcon.Info);
    }

    /// <summary>O balão do Windows aceita até 255 caracteres.</summary>
    private static string Short(string text) => text.Length > 250 ? text[..250] + "…" : text;

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
