using System;
using System.Linq;
using Microsoft.Win32;

namespace PerfilCerto.Core;

/// <summary>O que o PerfilCerto pode gravar neste notebook.</summary>
public enum Access
{
    /// <summary>O modelo testado (FX608JHR): tudo.</summary>
    Full,
    /// <summary>
    /// Outro notebook ASUS: só os comandos padrão que valem em qualquer ASUS (perfis de fábrica = modo
    /// da ASUS + plano Equilibrado do Windows, e limite de carga). Nada de ventoinhas, modo Eco ou
    /// clocks da placa, que dependem do modelo.
    /// </summary>
    AsusBasics,
    /// <summary>Outra marca, PC de mesa (até com placa-mãe ASUS) ou modelo ilegível: só lê sensores.</summary>
    ReadOnly,
}

/// <summary>
/// O PerfilCerto só foi testado no ASUS TUF Gaming F16 FX608JHR. Ele grava na BIOS da ASUS (modo,
/// ventoinhas, modo Eco, limite de carga) e mexe nos clocks da placa; em outro notebook os mesmos
/// comandos podem significar outra coisa. Por isso o acesso depende do modelo (veja Access).
/// </summary>
public static class TestedModel
{
    public const string Model = "FX608JHR";
    public const string Name = "ASUS TUF Gaming F16 (FX608JHR)";

    public const string ReadOnlyText =
        "Este notebook não é o " + Name + ", o único modelo em que o PerfilCerto foi testado, e não é da ASUS. " +
        "Para não arriscar o seu hardware, aqui ele só mostra sensores e roda o diagnóstico: " +
        "não troca perfis, não mexe na BIOS, nas ventoinhas, na bateria nem nos clocks da placa.";

    public const string AsusBasicsText =
        "Este ASUS não é o " + Name + ", o único modelo em que o PerfilCerto foi testado. Estão liberados só os " +
        "comandos padrão da ASUS: os perfis de fábrica (modo da ASUS e plano Equilibrado do Windows) e o limite de " +
        "carga da bateria. Perfis do PerfilCerto, otimização, pontuação, ventoinhas, modo Eco, clocks da placa e " +
        "instalação de drivers ficam desligados.";

    public const string DesktopText =
        "Este computador tem placa-mãe ASUS, mas não é um notebook ASUS reconhecido. Os comandos de modo e de bateria " +
        "são de notebook, então aqui o PerfilCerto só mostra sensores, roda o diagnóstico e, com placa NVIDIA, mede a pontuação " +
        "do jeito que o computador está: não troca perfis e não mexe na BIOS, nas ventoinhas nem nos clocks da placa.";

    /// <summary>O aviso para este notebook (vazio no modelo testado).</summary>
    public static string BlockedText => Level switch
    {
        Access.Full => "",
        Access.AsusBasics => AsusBasicsText,
        _ => _asusDesktop ? DesktopText : ReadOnlyText,
    };

    private static bool _asusDesktop;

    // Tipos de gabinete da SMBIOS (EnclosureType no registro) que são portáteis: portátil, laptop, notebook,
    // console de mão, subnotebook, tablet, conversível e destacável.
    private static readonly int[] PortableEnclosures = { 8, 9, 10, 11, 14, 30, 31, 32 };

    private static Access? _level;

    /// <summary>"FX608JHR.312" (versão da BIOS) ou "ASUS TUF Gaming F16 FX608JHR_FX608JHR" (nome do produto).</summary>
    public static bool IsTested(string? biosVersion, string? productName) =>
        DriverUpdates.BiosAndModel(biosVersion).Model.Equals(Model, StringComparison.OrdinalIgnoreCase)
        || (productName ?? "").Contains(Model, StringComparison.OrdinalIgnoreCase);

    public static Access LevelFor(string? biosVersion, string? productName, string? manufacturer, int? enclosure) =>
        IsTested(biosVersion, productName) ? Access.Full
        : IsAsus(manufacturer) && enclosure is int type && PortableEnclosures.Contains(type) ? Access.AsusBasics
        : Access.ReadOnly;

    private static bool IsAsus(string? manufacturer) => (manufacturer ?? "").Contains("ASUS", StringComparison.OrdinalIgnoreCase);

    public static Access Level => _level ??= Detect();

    /// <summary>Tudo liberado: só no modelo testado.</summary>
    public static bool WritesAllowed => Level == Access.Full;

    /// <summary>PC de mesa com placa-mãe ASUS: a pontuação mede só como ele está, sem trocar de perfil nem gravar nada.</summary>
    public static bool BenchCurrentOnly => Level == Access.ReadOnly && _asusDesktop;

    /// <summary>
    /// Fora dos notebooks ASUS, pontuação e estresse só rodam com a temperatura da placa medida, seja qual for. Num notebook ASUS,
    /// com a placa desligada no modo Eco, mede-se a integrada, e a BIOS informa a temperatura do processador.
    /// </summary>
    public static bool HeatRequired => NeedsHeat(Level);

    public static bool NeedsHeat(Access level) => level == Access.ReadOnly;

    public static bool IsAsusDesktop(Access level, string? manufacturer, string? board) =>
        level == Access.ReadOnly && (IsAsus(manufacturer) || IsAsus(board));

    /// <summary>Limite de carga e perfis de fábrica: em qualquer ASUS.</summary>
    public static bool AsusBasicsAllowed => Level != Access.ReadOnly;

    /// <summary>Se este perfil, desta fonte, pode ser aplicado aqui.</summary>
    public static bool CanApply(string profile, string source) =>
        Level == Access.Full
        || (Level == Access.AsusBasics && source == Config.SourceFactory && profile != ProfileNames.Manual);

    private static Access Detect()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            var level = LevelFor(key?.GetValue("BIOSVersion")?.ToString(), key?.GetValue("SystemProductName")?.ToString(),
                                 key?.GetValue("SystemManufacturer")?.ToString(), key?.GetValue("EnclosureType") as int?);
            _asusDesktop = IsAsusDesktop(level, key?.GetValue("SystemManufacturer")?.ToString(),
                                         key?.GetValue("BaseBoardManufacturer")?.ToString());
            if (level == Access.AsusBasics) Log.Info("ASUS não testado: só perfis de fábrica e limite de carga liberados");
            else if (level == Access.ReadOnly) Log.Info("Modelo não testado: o PerfilCerto fica só lendo sensores (nada é gravado)");
            return level;
        }
        catch (Exception ex)
        {
            Log.Error("Não deu para ler o modelo do notebook: o PerfilCerto fica só lendo sensores", ex);
            return Access.ReadOnly;
        }
    }
}
