using System.Collections.Generic;

namespace PerfilCerto.Core;

/// <summary>Resultado de uma troca de perfil.</summary>
/// <param name="Applied">false: a troca não foi feita (ou parou no meio), e o perfil ativo continua o de antes.</param>
public sealed record SwitchResult(string Profile, double Seconds, List<string> Warnings, bool Applied, bool Postponed = false)
{
    public static SwitchResult NotApplied(string profile, string why) => new(profile, 0, new List<string> { why }, Applied: false);

    /// <summary>A placa dedicada seria religada com o notebook prestes a dormir (ver SleepGuard).</summary>
    public static SwitchResult WaitForLid(string profile) =>
        new(profile, 0, new List<string> { "O notebook está para suspender, e religar a placa de vídeo agora pode travá-la. Troque de perfil com a tampa aberta." },
            Applied: false, Postponed: true);

    /// <summary>A troca foi feita, mas o config.json não gravou: a tela continua mostrando o perfil de antes.</summary>
    public static string NotSaved(string problem) =>
        $"A troca foi feita, mas a escolha não ficou gravada, e o PerfilCerto continua mostrando o perfil anterior. {problem}";

    /// <summary>A linha da aba Perfis.</summary>
    public string Describe()
    {
        string name = ProfileNames.Display(Profile), why = string.Join(" ", Warnings);
        if (!Applied) return $"{name} não foi ativado. {why}";
        return Warnings.Count == 0
            ? $"✓ {name} ativo · trocado em {Seconds:0.0} s."
            : $"{name} ativo, com aviso · trocado em {Seconds:0.0} s. {why}";
    }

    /// <summary>Para o fim da otimização: diz se o perfil entrou mesmo.</summary>
    public string DescribeActivation()
    {
        string name = ProfileNames.Display(Profile), why = string.Join(" ", Warnings);
        if (!Applied) return $"O perfil {name} não foi ativado: {why}";
        return Warnings.Count == 0 ? $"Perfil {name} ativado." : $"Perfil {name} ativado, com aviso: {why}";
    }
}
