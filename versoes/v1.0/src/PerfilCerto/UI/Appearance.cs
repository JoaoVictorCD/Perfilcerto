using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Runtime.InteropServices;
using PerfilCerto.Core;

namespace PerfilCerto.App.UI;

/// <summary>
/// Personalização visual (aba Personalização): um de três visuais prontos, espaçamento e tamanho do
/// texto. Cada visual define de uma vez cores, cantos e fontes. Guardada em config.json, chave
/// "aparencia". Sem animações: a troca é imediata, porque tudo na janela usa DynamicResource.
/// </summary>
public sealed record Appearance(string Visual, bool Compact, bool LargeText)
{
    /// <summary>Um visual pronto: paleta completa, cantos (painel, botão, aba) e fontes.</summary>
    public sealed record Look(string Key, string Name, bool Light, IReadOnlyDictionary<string, string> Colors,
                              double PanelRadius, double BtnRadius, string Sans, string Mono)
    {
        /// <summary>Com cantos retos a aba ativa ganha a barra lateral; arredondada, só o fundo.</summary>
        public bool Rounded => PanelRadius > 0;
    }

    // As fontes vão dentro do .exe (pasta Fontes): a Cascadia Mono vinha do pacote do Windows Terminal e,
    // quando a Store o atualizou, mudou de pasta com o programa aberto; o texto deixou de ser desenhado.
    // Depois de cada fonte vem a JetBrains Mono (que tem ■ ● ▸ ◆ ▲ →) e por fim fontes fixas do Windows.
    private const string Fallback = ", ./Fontes/#JetBrains Mono, Segoe UI, Segoe UI Symbol";
    private const string Barlow = "./Fontes/#Barlow" + Fallback;
    private const string Inter = "./Fontes/#Inter" + Fallback;
    private const string DmSans = "./Fontes/#DM Sans" + Fallback;
    private const string JetBrains = "./Fontes/#JetBrains Mono, Consolas, Segoe UI Symbol";
    private const string PlexMono = "./Fontes/#IBM Plex Mono" + Fallback;
    private static readonly Uri FontBase = new("pack://application:,,,/");

    public static readonly Look[] Looks =
    {
        new("grafite", "Grafite", false, new Dictionary<string, string>
        {
            ["Bg"] = "#0F110D", ["Panel"] = "#151812", ["Panel2"] = "#12150F", ["Line"] = "#2A2E24", ["Line2"] = "#3A4032",
            ["Text"] = "#E8E5D6", ["Dim"] = "#A7A895", ["Faint"] = "#8F907F", ["Disabled"] = "#5F6355", ["Accent"] = "#5AB8CB",
            ["OnAccent"] = "#0F110D", ["Ok"] = "#9CC46A", ["Warn"] = "#D9973A", ["Bad"] = "#DE6D4A", ["Hover"] = "#1E221A",
            ["NavOn"] = "#1B2019",
        }, 10, 6, Barlow, JetBrains),
        new("terminal", "Terminal", false, new Dictionary<string, string>
        {
            ["Bg"] = "#070907", ["Panel"] = "#0C100C", ["Panel2"] = "#0A0D0A", ["Line"] = "#1F2A1F", ["Line2"] = "#2E3D2E",
            ["Text"] = "#C8F0C0", ["Dim"] = "#8FB98A", ["Faint"] = "#6C8F67", ["Disabled"] = "#4A5F47", ["Accent"] = "#59E07A",
            ["OnAccent"] = "#041006", ["Ok"] = "#59E07A", ["Warn"] = "#E0B040", ["Bad"] = "#E0604A", ["Hover"] = "#121A12",
            ["NavOn"] = "#0F1A10",
        }, 0, 0, JetBrains, JetBrains),
        new("papel", "Papel", true, new Dictionary<string, string>
        {
            ["Bg"] = "#ECE8DF", ["Panel"] = "#FBFAF7", ["Panel2"] = "#F4F1EA", ["Line"] = "#CFC8B8", ["Line2"] = "#B4AC98",
            ["Text"] = "#1D1F1B", ["Dim"] = "#4E5146", ["Faint"] = "#5A5D52", ["Disabled"] = "#A39E8F", ["Accent"] = "#2A54C4",
            ["OnAccent"] = "#FFFFFF", ["Ok"] = "#256530", ["Warn"] = "#814C0D", ["Bad"] = "#A6361F", ["Hover"] = "#E3DED3",
            ["NavOn"] = "#CFC7B6", ["NavOnText"] = "#1F44A8", ["Side"] = "#E2DDD2",
            ["SegTrack"] = "#E2DDD2", ["SegLine"] = "#CFC8B8", ["AccentSoft"] = "#FFFFFF",
        }, 14, 8, DmSans, PlexMono),
        // Nos visuais claros as camadas ficam bem separadas: abas e cabeçalho, fundo cinza e painéis
        // brancos com borda visível (painel/fundo ≥ 1,15:1, borda/painel ≥ 1,5:1; texto ≥ 4,5:1).
        // Vidro: inspirado no macOS. Cabeçalho e abas um tom abaixo do conteúdo, aba escolhida em pílula
        // azul com texto branco, opções como pílula branca num trilho cinza.
        new("vidro", "Vidro claro", true, new Dictionary<string, string>
        {
            ["Bg"] = "#EDEDF0", ["Panel"] = "#FFFFFF", ["Panel2"] = "#F6F6F8", ["Line"] = "#CFCFD6", ["Line2"] = "#B4B4BC",
            ["Text"] = "#1D1D1F", ["Dim"] = "#4D4D52", ["Faint"] = "#5A5A5F", ["Disabled"] = "#A8A8AE", ["Accent"] = "#0060C0",
            ["OnAccent"] = "#FFFFFF", ["Ok"] = "#1C7030", ["Warn"] = "#8E5300", ["Bad"] = "#B8261A", ["Hover"] = "#E4E4E9",
            ["NavOn"] = "#0060C0", ["NavOnText"] = "#FFFFFF", ["Side"] = "#E0E0E6",
            ["SegTrack"] = "#DCDCE2", ["SegLine"] = "#C9C9D0", ["AccentSoft"] = "#FFFFFF",
        }, 12, 7, Inter, JetBrains),
        new("vidro-escuro", "Vidro escuro", false, new Dictionary<string, string>
        {
            ["Bg"] = "#1E1E20", ["Panel"] = "#2A2A2D", ["Panel2"] = "#242427", ["Line"] = "#3A3A3D", ["Line2"] = "#4A4A4E",
            ["Text"] = "#F5F5F7", ["Dim"] = "#C7C7CC", ["Faint"] = "#A1A1A6", ["Disabled"] = "#636366", ["Accent"] = "#409CFF",
            ["OnAccent"] = "#06121F", ["Ok"] = "#4CD07A", ["Warn"] = "#FFB340", ["Bad"] = "#FF6961", ["Hover"] = "#323236",
            ["NavOn"] = "#409CFF", ["NavOnText"] = "#06121F", ["Side"] = "#252528",
            ["SegTrack"] = "#3A3A3D", ["SegLine"] = "#3A3A3D", ["AccentSoft"] = "#636366",
        }, 12, 7, Inter, JetBrains),
    };

    /// <summary>Cores que só alguns visuais trocam; os outros usam estas, tiradas da paleta.</summary>
    private static string Optional(Look look, string key) => look.Colors.TryGetValue(key, out var hex) ? hex : key switch
    {
        "Side" => look.Colors["Bg"],
        "NavOnText" => look.Colors["Accent"],
        "SegTrack" => look.Colors["Panel2"],
        "SegLine" => look.Colors["Line2"],
        _ => throw new ArgumentException(key),
    };

    /// <summary>Uma cor de um visual, mesmo sem ele estar aplicado (miniaturas).</summary>
    internal static Brush BrushOf(Look look, string key) => Brush(Optional(look, key));

    public static readonly Appearance Default = new("grafite", false, false);

    /// <summary>O visual escolhido; um nome desconhecido cai no primeiro.</summary>
    public Look Current => Array.Find(Looks, l => l.Key == Visual) ?? Looks[0];

    public static Appearance Load()
    {
        try
        {
            if (Config.Load().Root["aparencia"] is not JsonObject o) return Default;
            // Configuração antiga (tema + cor de destaque): o claro vira Papel, o escuro vira Grafite.
            string visual = (string?)o["visual"] ?? ((string?)o["tema"] == "claro" ? "papel" : Default.Visual);
            return new Appearance(visual,
                                  o["compacto"]?.GetValue<bool>() ?? false,
                                  o["texto_grande"]?.GetValue<bool>() ?? false);
        }
        catch (InvalidOperationException) { return Default; }
    }

    /// <summary>null = gravado; senão, a mensagem para a tela.</summary>
    public string? Save()
    {
        var cfg = Config.Load();
        cfg.Root["aparencia"] = new JsonObject
        {
            ["visual"] = Current.Key, ["compacto"] = Compact, ["texto_grande"] = LargeText,
        };
        return cfg.TrySave();
    }

    public bool IsLight => Current.Light;

    /// <summary>Troca os recursos do aplicativo: a janela aberta muda na hora.</summary>
    public void Apply(ResourceDictionary res)
    {
        var look = Current;
        foreach (var (key, hex) in look.Colors)
            res[key] = Brush(hex);
        foreach (string key in new[] { "Side", "NavOnText", "SegTrack", "SegLine" })
            res[key] = Brush(Optional(look, key));
        // Fundo da opção escolhida num grupo: a cor de destaque bem diluída no painel (ou a do visual).
        res["AccentSoft"] = Brush(look.Colors.TryGetValue("AccentSoft", out var soft) ? soft
            : Blend(look.Colors["Accent"], look.Colors["Panel"], look.Light ? 0.14 : 0.24));
        res["Sans"] = new FontFamily(FontBase, look.Sans);
        res["Mono"] = new FontFamily(FontBase, look.Mono);
        res["PanelMargin"] = Compact ? new Thickness(0, 0, 0, 8) : new Thickness(0, 0, 0, 14);
        res["HeadMargin"] = Compact ? new Thickness(14, 6, 14, 6) : new Thickness(14, 9, 14, 9);
        res["BtnPadding"] = Compact ? new Thickness(12, 5, 12, 5) : new Thickness(16, 8, 16, 8);
        res["NavPadding"] = Compact ? new Thickness(12, 7, 12, 7) : new Thickness(14, 11, 14, 11);
        res["SegPadding"] = Compact ? new Thickness(10, 5, 10, 5) : new Thickness(14, 8, 14, 8);
        res["PanelRadius"] = new CornerRadius(look.PanelRadius);
        res["BtnRadius"] = new CornerRadius(look.BtnRadius);
        res["NavRadius"] = new CornerRadius(look.BtnRadius);
        res["NavBar"] = look.Rounded ? new Thickness(0) : new Thickness(3, 0, 0, 0);
        res["NavMargin"] = look.Rounded ? new Thickness(10, 1, 10, 1) : new Thickness(0);
        res["SegMargin"] = new Thickness(0);
    }

    /// <summary>Tamanho do texto: a janela inteira em escala (o layout acompanha).</summary>
    public double Scale => LargeText ? 1.15 : 1.0;

    /// <summary>
    /// Rede de segurança: se ainda assim o Windows não abrir o arquivo de uma fonte (a janela não
    /// consegue desenhar o texto), troca as duas por Arial e Courier New, que vêm em todo Windows.
    /// false = já tinha trocado.
    /// </summary>
    public static bool UseFallbackFonts(ResourceDictionary res)
    {
        if (res["Sans"] is FontFamily f && f.Source == "Arial") return false;
        res["Sans"] = new FontFamily("Arial");
        res["Mono"] = new FontFamily("Courier New");
        return true;
    }

    /// <summary>O erro é o WPF sem conseguir abrir o arquivo de uma fonte?</summary>
    public static bool IsFontFailure(Exception ex) =>
        ex is System.IO.FileNotFoundException or System.IO.FileFormatException or UnauthorizedAccessException
        && (ex.StackTrace?.Contains("GlyphTypeface", StringComparison.Ordinal) ?? false);

    /// <summary>Barra de título do Windows na cor do tema (Windows 10 20H1+ e 11).</summary>
    public void ApplyTitleBar(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        int dark = IsLight ? 0 : 1;
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));          // DWMWA_USE_IMMERSIVE_DARK_MODE
        var bg = ((SolidColorBrush)Brush(Optional(Current, "Side"))).Color;     // emenda com o cabeçalho
        int caption = bg.R | (bg.G << 8) | (bg.B << 16);                   // COLORREF (BGR)
        DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int));       // DWMWA_CAPTION_COLOR (Windows 11)
    }

    private static Brush Brush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    /// <summary>Mistura duas cores: amount da primeira sobre a segunda ("#RRGGBB").</summary>
    public static string Blend(string top, string under, double amount)
    {
        var a = (Color)ColorConverter.ConvertFromString(top);
        var b = (Color)ColorConverter.ConvertFromString(under);
        byte Mix(byte x, byte y) => (byte)Math.Round(x * amount + y * (1 - amount));
        return $"#{Mix(a.R, b.R):X2}{Mix(a.G, b.G):X2}{Mix(a.B, b.B):X2}";
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
}
