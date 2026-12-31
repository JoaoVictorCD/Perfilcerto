using System.Collections.Generic;
using System.Linq;

namespace PerfilCerto.Core;

/// <summary>O que uma verificação de drivers encontrou, e o que ela não conseguiu ver.</summary>
/// <param name="Missing">A lista que a ASUS devolveu vazia ("a lista de drivers" ou "a BIOS"); null = vieram as duas.</param>
/// <param name="NvidiaNote">Por que a placa NVIDIA não veio do site da NVIDIA; null = veio.</param>
public sealed record DriverCheck(List<DriverItem> Items, string? Missing, string? NvidiaNote)
{
    private const string DriverList = "a lista de drivers";

    /// <summary>Chamado com a lista só da ASUS, antes de a placa NVIDIA trocar de fonte.</summary>
    public static string? MissingFrom(IReadOnlyCollection<DriverItem> asus) =>
        !asus.Any(i => !i.IsBios) ? DriverList : !asus.Any(i => i.IsBios) ? "a BIOS" : null;

    /// <summary>"Tudo em dia" só quando as duas listas vieram.</summary>
    public string Headline()
    {
        var news = Items.Where(d => d.Status == "nova").ToList();
        string missing = Missing is null ? "" : $"A ASUS não mandou {Missing} agora: tente de novo mais tarde. ";
        if (news.Count == 0) return Missing is null ? "Tudo em dia. " : missing + "No que deu para comparar, nada novo. ";
        return $"{news.Count} {(news.Count == 1 ? "atualização disponível" : "atualizações disponíveis")}" +
               (news.Any(d => d.IsBios) ? " (a da BIOS é feita à mão). " : ". ") + missing;
    }

    /// <summary>De onde veio o driver da placa NVIDIA.</summary>
    public string Sources() => NvidiaNote is null
        ? " Placa NVIDIA direto do site da NVIDIA; o resto, da ASUS."
        : $" {NvidiaNote}" + (Missing == DriverList ? "" : " Vale a lista da ASUS.");
}
