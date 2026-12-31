using System;

namespace PerfilCerto.Core;

/// <summary>A placa dedicada vista pelo Windows, e não pela BIOS.</summary>
public enum GpuPresence
{
    /// <summary>Funciona, está desligada de verdade ou foi desativada pela pessoa.</summary>
    Fine,
    /// <summary>A BIOS diz que o modo Eco a desligou, mas ela continua no Windows.</summary>
    StillThere,
    /// <summary>Está ligada, mas o Windows não consegue usá-la (código 43, por exemplo).</summary>
    Failed,
}

/// <summary>
/// A placa travada. Em 30/12/2026 ela falhou ao voltar do modo Eco (código 43); pedido de novo, o Eco foi
/// confirmado pela BIOS e a placa continuou no Windows. Com a tampa fechada, o notebook gastou 30 W, contra
/// 1,3 W na noite anterior, e esquentou. Aqui fica só a decisão, sem hardware nem tela.
/// </summary>
public sealed class StuckGpu
{
    /// <summary>CM_PROB_FAILED_POST_START (cfg.h): o driver avisou que a placa parou de funcionar. Os outros códigos
    /// (sem driver, falta reiniciar) aparecem ao mexer no driver e não contam.</summary>
    public const int FailedCode = 43;
    private const int DisabledCode = 22;              // CM_PROB_DISABLED (cfg.h)
    private const int ChecksToConfirm = 2;            // um problema de instantes não vira aviso
    public static readonly TimeSpan CheckGap = TimeSpan.FromSeconds(30);     // duas leituras juntas valem uma
    public static readonly TimeSpan RepeatOnBattery = TimeSpan.FromMinutes(15);

    private int _seen;
    private DateTime _seenAt;
    private DateTime? _notifiedAt;
    private bool _notifiedOnBattery;

    public GpuPresence State { get; private set; }

    /// <summary>Vista travada na última conferência.</summary>
    public bool Suspected => _seen > 0;

    /// <summary>Vista travada em conferências seguidas.</summary>
    public bool Confirmed => _seen >= ChecksToConfirm;

    /// <summary>A placa saiu do Windows (ou a pessoa a desativou)?</summary>
    public static bool Left(int? problem) => problem is null or DisabledCode;

    /// <param name="parked">O programa desligou a placa (modo Eco).</param>
    /// <param name="problem">O código de problema do Windows (0 = nenhum); null = a placa não aparece.</param>
    /// <param name="ecoOn">O que a BIOS diz agora. Só é perguntada se a placa aparece sem problema: outro programa
    /// pode tê-la religado, e a resposta às vezes demora.</param>
    public static GpuPresence Judge(bool parked, int? problem, Func<bool> ecoOn) => problem switch
    {
        FailedCode => parked ? GpuPresence.StillThere : GpuPresence.Failed,
        0 when parked && ecoOn() => GpuPresence.StillThere,
        _ => GpuPresence.Fine,
    };

    public void Observe(GpuPresence state, DateTime now)
    {
        State = state;
        if (state == GpuPresence.Fine)
        {
            _seen = 0;
            _notifiedAt = null;
            return;
        }
        if (_seen > 0 && now - _seenAt < CheckGap) return;
        _seen++;
        _seenAt = now;
    }

    /// <summary>Avisa ao confirmar, ao sair da tomada e, na bateria, de tempos em tempos: é quando se guarda o notebook.</summary>
    public bool ShouldNotify(bool? onAc, DateTime now) =>
        Confirmed && (_notifiedAt is not DateTime last
                      || (onAc == false && (!_notifiedOnBattery || now - last >= RepeatOnBattery)));

    public void MarkNotified(bool? onAc, DateTime now) => (_notifiedAt, _notifiedOnBattery) = (now, onAc == false);

    /// <summary>
    /// Fechou a tampa: hibernar no lugar de suspender? Só se fechar a tampa já suspenderia: quem escolheu "nada",
    /// "hibernar" ou "desligar" fica com a escolha dele. Vale também na tomada: tirar o carregador depois, com o
    /// notebook suspenso, não acorda o programa para decidir de novo. O código 43 basta, mesmo visto só agora (a placa
    /// pode travar no meio de uma troca de perfil); sem ele, precisa ter sido vista antes, porque desligar leva segundos.
    /// </summary>
    /// <param name="wasStillThere">Vista ligada com o modo Eco na última conferência.</param>
    /// <param name="otherScreen">Há outra tela em uso: na tomada, a pessoa pode seguir trabalhando com a tampa fechada.</param>
    public static bool ShouldHibernate(int? problem, bool wasStillThere, bool? onAc, bool lidSleeps, bool otherScreen) =>
        (problem == FailedCode || (problem == 0 && wasStillThere)) && lidSleeps && !(onAc == true && otherScreen);

    public static readonly TimeSpan RequestLimit = TimeSpan.FromSeconds(5);

    /// <summary>O pedido ainda vale? O Windows pode congelar o programa no meio da decisão e só soltá-lo quando a pessoa
    /// abre a tampa: hibernar nessa hora seria na frente dela.</summary>
    /// <param name="askedAt">Quando a tampa fechou (ou a energia ou a tela mudou), num relógio que conta a suspensão.</param>
    public static bool StillWanted(DateTime askedAt, DateTime now, bool lidClosed) =>
        lidClosed && now >= askedAt && now - askedAt <= RequestLimit;

    public const string NotifyTitle = "A placa de vídeo travou";

    public const string NotifyText =
        "A placa NVIDIA não responde e pode continuar gastando bateria e esquentando, mesmo com a tampa fechada. " +
        "Salve o que estiver aberto e reinicie o Windows antes de guardar o notebook.";

    /// <summary>Vai junto com o aviso se a hibernação não existe ou está desligada.</summary>
    public const string NoHibernationText = " A hibernação está desligada: não feche a tampa.";

    public const string FailedText =
        "O Windows marcou a placa NVIDIA com erro (código 43): ela pode continuar gastando bateria e esquentando. " +
        "Salve o que estiver aberto e reinicie o Windows antes de fechar a tampa ou guardar o notebook.";

    /// <summary>GpuHolder.Hung. Os 5 minutos são uma escolha: em 30/12/2026 o reinício não terminou em 40.</summary>
    public const string HungText =
        "A placa NVIDIA não responde, e insistir pode prender o Windows. Não feche a tampa: salve tudo e use Reiniciar, não Desligar. " +
        "Se passar de 5 minutos, segure o botão de ligar até o notebook apagar e ligue de novo.";

    /// <summary>Quando o Windows ligou. O contador inclui o tempo suspenso.</summary>
    public static DateTime BootedAt() => DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);

    /// <summary>O programa desistiu da placa desde que o Windows ligou?</summary>
    /// <param name="gaveUpAt">Quando desistiu. No futuro, o relógio foi atrasado depois: não vale.</param>
    public static bool StillGivenUp(DateTime? gaveUpAt, DateTime bootedAt, DateTime now) => gaveUpAt >= bootedAt && gaveUpAt <= now;

    public const string StillThereText =
        "O modo Eco foi ligado, mas a placa NVIDIA continua aparecendo no Windows: ela pode estar ligada, gastando bateria e " +
        "esquentando. Salve o que estiver aberto e reinicie o Windows antes de fechar a tampa ou guardar o notebook.";
}
