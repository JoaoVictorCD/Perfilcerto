namespace PerfilCerto.Core;

public static class ProfileNames
{
    public const string Economia = "economia";
    public const string Equilibrado = "equilibrado";
    public const string Desempenho = "desempenho";
    public const string Manual = "manual";

    /// <summary>Só na pontuação de um PC de mesa: como o computador está, sem trocar de perfil.</summary>
    public const string Current = "atual";

    public static readonly string[] Main = { Economia, Equilibrado, Desempenho };
    public static readonly string[] All = { Economia, Equilibrado, Desempenho, Manual };

    /// <summary>O nome para mostrar, com "(fábrica)" quando é o perfil de fábrica da ASUS.</summary>
    public static string Label(string name, string source) =>
        Display(name) + (source == Config.SourceFactory ? " (fábrica)" : "");

    public static string Display(string name) => name switch
    {
        Economia => "Economia",
        Equilibrado => "Equilibrado",
        Desempenho => "Desempenho",
        Manual => "Manual",
        Current => "Perfil atual",
        _ => name,
    };

    /// <summary>Modo da ASUS de cada perfil de fábrica.</summary>
    public static int FactoryAsusMode(string name) => name switch
    {
        Economia => AsusModes.Silent,
        Desempenho => AsusModes.Turbo,
        _ => AsusModes.Balanced,
    };
}
