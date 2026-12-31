using System;
using System.Globalization;
using System.Linq;

namespace PerfilCerto.Core;

/// <summary>
/// O que aparece em Personalização, parte Recursos: um cartão por função que se instala. Instalar não baixa nada.
/// Quem diz se está instalada é a configuração de cada função; aqui não há lista própria para sair do passo.
/// </summary>
public static class FeatureCatalog
{
    public const string Game = "tela-do-jogo";
    public const string AllCards = "Todos", InstalledCards = "Instalados", Desktop = "Área de trabalho", Games = "Jogos";

    public sealed record Card(string Key, string Name, string What, string Group);

    public static readonly string[] Filters = [AllCards, InstalledCards, Desktop, Games];

    public static readonly Card[] All =
    [
        .. MacShellFeatures.All.Select(f => new Card(f.Key, f.Name, f.What, Desktop)),
        new(Game, "Tela do jogo", "FPS, temperaturas, uso e o que está limitando, num canto do jogo.", Games),
    ];

    /// <summary>Os cartões do filtro e da busca, na ordem do catálogo. A busca ignora acento e maiúscula.</summary>
    public static Card[] Find(string filter, string? search, Func<string, bool> installed)
    {
        var words = (search ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return All.Where(c => filter switch
        {
            AllCards => true,
            InstalledCards => installed(c.Key),
            _ => c.Group == filter,
        }).Where(c => words.All(w => Contains($"{c.Name} {c.What} {c.Group}", w))).ToArray();
    }

    private static bool Contains(string text, string word) =>
        CultureInfo.InvariantCulture.CompareInfo.IndexOf(text, word, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
}
