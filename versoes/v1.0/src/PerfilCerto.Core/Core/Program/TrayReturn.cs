using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace PerfilCerto.Core;

/// <summary>
/// Depois de fechada, a janela continuava inteira na memória, e nem descartá-la devolvia (medido em 28/12/2026 num
/// programa de teste: 147 MB aberta, 132 escondida, 111 descartada, contra 17 só com o ícone). Por isso o PerfilCerto
/// abre uma cópia só com o ícone e sai. A cópia continua de onde este parou: não reaplica o perfil. Aqui fica a
/// decisão e o que uma cópia conta para a outra, sem janela nem hardware.
/// </summary>
public static class TrayReturn
{
    /// <summary>Quem fecha e logo abre de novo não espera a janela ser montada outra vez.</summary>
    public static readonly TimeSpan MinHidden = TimeSpan.FromMinutes(2);

    /// <summary>Um aviso recente some junto com o ícone, e uma mudança de energia ainda pode estar sendo tratada.</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromMinutes(1);

    /// <summary>Quanto esta cópia espera a nova dizer que está pronta (WPF aberto e agente conectado).</summary>
    public static readonly TimeSpan ReadyLimit = TimeSpan.FromSeconds(20);

    /// <summary>Quanto a nova espera a vez depois de pronta. Maior que o tempo de esta soltar tudo.</summary>
    public static readonly TimeSpan WaitPrevious = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(100);

    public enum Outcome { Passed, NoLongerWanted, NextFailed }

    private const string Arg = "--recolhido", AcArg = "--tomada=", NotifiedArg = "--avisada=";

    /// <param name="OnAc">Na tomada quando a cópia anterior saiu; null = o Windows não sabia.</param>
    /// <param name="NotifiedVersion">A atualização que já foi avisada: não avisa outra vez.</param>
    public sealed record Handover(bool? OnAc, string? NotifiedVersion);

    /// <param name="hidden">Há quanto tempo a janela está fechada; null = aberta, nunca aberta ou fechada com algo em andamento.</param>
    /// <param name="busy">Teste, troca de perfil, atualização ou outra tarefa em andamento.</param>
    /// <param name="problem">Um problema de hardware que só esta cópia conhece (limite recusado, placa sem responder).</param>
    public static bool ShouldReturn(TimeSpan? hidden, TimeSpan sinceNotice, TimeSpan sincePowerChange, bool busy, bool problem) =>
        hidden >= MinHidden && sinceNotice >= Quiet && sincePowerChange >= Quiet && !busy && !problem;

    /// <summary>Só solta a vez depois de a cópia nova dizer que está pronta. Sem isso, encerra a nova e esta continua
    /// como estava: o programa nunca some por causa da memória.</summary>
    /// <param name="stillWanted">Perguntado de novo no fim: a pessoa pode ter aberto a janela durante a espera.</param>
    public static async Task<Outcome> PassAsync(Func<bool> ready, Func<bool> exited, Func<bool> stillWanted,
                                                Action drop, Action leave, Func<TimeSpan, Task>? wait = null)
    {
        wait ??= Task.Delay;
        bool isReady = ready();
        for (var waited = TimeSpan.Zero; !isReady && !exited() && waited < ReadyLimit; waited += Step)
        {
            await wait(Step);
            isReady = ready();
        }
        if (isReady && !exited() && stillWanted())
        {
            leave();
            return Outcome.Passed;
        }
        bool failed = !isReady || exited();
        drop();
        return failed ? Outcome.NextFailed : Outcome.NoLongerWanted;
    }

    public static string[] Arguments(Handover h)
    {
        var args = new List<string> { "--bandeja", Arg };
        if (h.OnAc is bool ac) args.Add(AcArg + (ac ? "sim" : "nao"));
        if (h.NotifiedVersion is string version) args.Add(NotifiedArg + version);
        return args.ToArray();
    }

    /// <summary>null = abertura comum.</summary>
    public static Handover? Parse(IReadOnlyCollection<string> args)
    {
        if (!args.Contains(Arg)) return null;
        string? After(string prefix) => args.FirstOrDefault(a => a.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];
        return new Handover(After(AcArg) switch { "sim" => true, "nao" => false, _ => null }, After(NotifiedArg));
    }
}
