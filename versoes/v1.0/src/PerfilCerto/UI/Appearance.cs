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
/// Personalização visual (aba Sobre): tema escuro ou claro, cor de destaque, espaçamento e
/// tamanho do texto. Guardada em config.json, chave "aparencia". Sem animações: a troca é
/// imediata, porque tudo na janela usa DynamicResource.
/// </summary>
public sealed record Appearance(string Theme, string Accent, bool Compact, bool LargeText, bool Rounded = false)
{
    public const string Dark = "escuro", Light = "claro";
    public static readonly Appearance Default = new(Dark, "caqui", false, false);

    /// <summary>Cores de destaque: (nome, no tema escuro, no tema claro).</summary>
    public static readonly (string Key, string Name, string OnDark, string OnLight)[] Accents =
    {
        ("caqui", "Cáqui", "#C8B45A", "#7D6E1E"),
        ("ambar", "Âmbar", "#E0A040", "#A2620E"),
        ("ciano", "Ciano", "#5AB8C8", "#1C7584"),
        ("verde", "Verde", "#8DB35A", "#4C7426"),
        ("branco", "Branco", "#E4E7DC", "#262B22"),
    };

    private static readonly Dictionary<string, string> DarkPalette = new()
    {
        ["Bg"] = "#0D100C", ["Panel"] = "#141912", ["Panel2"] = "#10140E", ["Line"] = "#273022", ["Line2"] = "#394531",
        ["Text"] = "#D5DBC9", ["Dim"] = "#848E7A", ["Faint"] = "#7E8774", ["Disabled"] = "#5B6453", ["Ok"] = "#8DB35A", ["Warn"] = "#D9973A",
        ["Bad"] = "#C9533B", ["Hover"] = "#1E2418", ["NavOn"] = "#181E15", ["OnAccent"] = "#11140F",
    };

    private static readonly Dictionary<string, string> LightPalette = new()
    {
        ["Bg"] = "#ECEEE6", ["Panel"] = "#F7F8F3", ["Panel2"] = "#E4E7DD", ["Line"] = "#D2D7C7", ["Line2"] = "#B5BCA7",
        ["Text"] = "#1C2118", ["Dim"] = "#566050", ["Faint"] = "#6B7362", ["Disabled"] = "#9AA28F", ["Ok"] = "#4C7426", ["Warn"] = "#9E5F12",
        ["Bad"] = "#A2381F", ["Hover"] = "#DFE3D5", ["NavOn"] = "#E2E6D8", ["OnAccent"] = "#FFFFFF",
    };

    public static Appearance Load()
    {
        try
        {
            if (Config.Load().Root["aparencia"] is not JsonObject o) return Default;
            return new Appearance((string?)o["tema"] == Light ? Light : Dark,
                                  (string?)o["destaque"] ?? Default.Accent,
                                  o["compacto"]?.GetValue<bool>() ?? false,
                                  o["texto_grande"]?.GetValue<bool>() ?? false,
                                  o["cantos_arredondados"]?.GetValue<bool>() ?? false);
        }
        catch (InvalidOperationException) { return Default; }
    }

    public void Save()
    {
        var cfg = Config.Load();
        cfg.Root["aparencia"] = new JsonObject
        {
            ["tema"] = Theme, ["destaque"] = Accent, ["compacto"] = Compact, ["texto_grande"] = LargeText,
            ["cantos_arredondados"] = Rounded,
        };
        cfg.Save();
    }

    public bool IsLight => Theme == Light;

    /// <summary>Troca os recursos do aplicativo: a janela aberta muda na hora.</summary>
    public void Apply(ResourceDictionary res)
    {
        foreach (var (key, hex) in IsLight ? LightPalette : DarkPalette)
            res[key] = Brush(hex);
        var accent = Array.Find(Accents, a => a.Key == Accent);
        if (accent.Key is null) accent = Accents[0];
        string accentHex = IsLight ? accent.OnLight : accent.OnDark;
        res["Accent"] = Brush(accentHex);
        // Fundo da opção escolhida num grupo: a cor de destaque bem diluída no painel.
        res["AccentSoft"] = Brush(Blend(accentHex, (IsLight ? LightPalette : DarkPalette)["Panel"], IsLight ? 0.22 : 0.28));
        res["PanelMargin"] = Compact ? new Thickness(0, 0, 0, 8) : new Thickness(0, 0, 0, 14);
        res["HeadMargin"] = Compact ? new Thickness(10, 6, 10, 6) : new Thickness(12, 9, 12, 9);
        res["BtnPadding"] = Compact ? new Thickness(12, 5, 12, 5) : new Thickness(16, 8, 16, 8);
        res["NavPadding"] = Compact ? new Thickness(12, 7, 12, 7) : new Thickness(14, 11, 14, 11);
        res["SegPadding"] = Compact ? new Thickness(10, 5, 10, 5) : new Thickness(14, 8, 14, 8);
        // Cantos: painéis arredondados, botões e seletores em pílula, abas com fundo em vez da barra lateral.
        res["PanelRadius"] = new CornerRadius(Rounded ? 10 : 0);
        res["BtnRadius"] = new CornerRadius(Rounded ? 6 : 0);
        res["NavRadius"] = new CornerRadius(Rounded ? 6 : 0);
        res["NavBar"] = Rounded ? new Thickness(0) : new Thickness(3, 0, 0, 0);
        res["NavMargin"] = Rounded ? new Thickness(10, 1, 10, 1) : new Thickness(0);
        res["SegMargin"] = new Thickness(0);
    }

    /// <summary>Tamanho do texto: a janela inteira em escala (o layout acompanha).</summary>
    public double Scale => LargeText ? 1.15 : 1.0;

    /// <summary>Barra de título do Windows na cor do tema (Windows 10 20H1+ e 11).</summary>
    public void ApplyTitleBar(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        int dark = IsLight ? 0 : 1;
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));          // DWMWA_USE_IMMERSIVE_DARK_MODE
        var bg = ((SolidColorBrush)Brush(IsLight ? LightPalette["Bg"] : DarkPalette["Bg"])).Color;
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
