namespace PerfilCerto.Core;

public static class AsusModes
{
    public const int Balanced = 0, Turbo = 1, Silent = 2;

    public static string Display(int? mode) => mode switch
    {
        Balanced => "Equilibrado",
        Turbo => "Turbo",
        Silent => "Silencioso",
        _ => "—",
    };
}
