using System.Collections.Generic;

namespace PerfilCerto.Core;

/// <summary>
/// O que dizer sobre a volta à fonte e ao perfil de antes da pontuação 3D.
/// Confirmed = false: o config.json não mostra a volta, e o usuário precisa escolher o perfil de novo.
/// </summary>
public sealed record BenchRestore(string Text, bool Confirmed)
{
    /// <summary>O que dizer quando a pontuação acabou sem nenhum resultado. restore null = ela nem começou.</summary>
    public static string WithoutResults(BenchRestore? restore) => restore is null
        ? "Não deu para começar: espere a troca de perfil, a otimização ou o diagnóstico terminar."
        : $"Pontuação cancelada antes do primeiro resultado. {restore.Text}";

    /// <param name="saveProblem">A falha ao gravar a fonte de antes; null = gravada.</param>
    /// <param name="warnings">Os avisos da troca de volta: o arquivo pode estar certo sem o hardware ter aceitado tudo.</param>
    public static BenchRestore From(string beforeSource, string? beforeProfile, string nowSource, string? nowProfile,
                                    string? saveProblem, IReadOnlyCollection<string> warnings)
    {
        if (saveProblem is not null || nowSource != beforeSource || (beforeProfile is not null && nowProfile != beforeProfile))
            return new("Não deu para confirmar a volta ao que estava antes. Na aba Perfis, escolha a fonte " +
                       (beforeSource == Config.SourceFactory ? "de fábrica" : "PerfilCerto") +
                       (beforeProfile is null ? "." : $" e o perfil {ProfileNames.Display(beforeProfile)}.") +
                       (saveProblem is null ? "" : " " + saveProblem), Confirmed: false);
        if (beforeProfile is null)
            return new("Não havia um perfil escolhido antes" +
                       (nowProfile is null ? "." : $": o {ProfileNames.Display(nowProfile)} ficou ativo."), Confirmed: true);
        return new(warnings.Count == 0
            ? "O perfil de antes voltou."
            : $"A volta ao perfil {ProfileNames.Display(beforeProfile)} deu aviso: {string.Join(" ", warnings)}", Confirmed: true);
    }
}
