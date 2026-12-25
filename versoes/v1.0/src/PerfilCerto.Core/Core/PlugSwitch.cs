namespace PerfilCerto.Core;

/// <summary>
/// A troca automática ao sair da tomada: Economia na bateria e, de volta à tomada, o perfil de antes.
/// Só a decisão, sem hardware. O perfil guardado também marca "esta saída da tomada já foi tratada": quem
/// escolher outro perfil na bateria fica com ele, e repetir a pergunta não troca nada de novo.
/// </summary>
public static class PlugSwitch
{
    /// <param name="Remember">O perfil da tomada a guardar; null = nenhum.</param>
    /// <param name="SwitchTo">O perfil a ativar; null = continua o de agora.</param>
    public sealed record Step(string? Remember, string? SwitchTo);

    /// <summary>null = nada a fazer.</summary>
    /// <param name="onAc">null = o Windows não sabe dizer; na dúvida, nada muda.</param>
    public static Step? Decide(bool enabled, bool? onAc, string? active, string? remembered)
    {
        if (!enabled) return remembered is null ? null : new Step(null, null);
        if (onAc is null || active is null) return null;
        if (onAc == false)
            return remembered is not null ? null
                 : new Step(active, active == ProfileNames.Economia ? null : ProfileNames.Economia);
        if (remembered is null) return null;
        bool back = active == ProfileNames.Economia && remembered != ProfileNames.Economia;
        return new Step(null, back ? remembered : null);
    }

    /// <summary>Lê a configuração, decide e grava o que lembrar. A troca em si fica com quem chama.</summary>
    /// <returns>O perfil a ativar (null = nenhum) e, se não gravou, o motivo: aí nada deve ser trocado.</returns>
    public static (string? SwitchTo, string? Problem) Advance(bool? onAc, string? file = null)
    {
        var cfg = Config.Load(file);
        if (cfg.Unread) return (null, null);           // tenta de novo no próximo minuto
        if (Decide(cfg.EconomyOnBattery, onAc, cfg.ActiveProfile, cfg.PluggedProfile) is not Step step) return (null, null);
        cfg.PluggedProfile = step.Remember;
        return cfg.TrySave() is string problem ? (null, problem) : (step.SwitchTo, null);
    }

    /// <summary>Liga ou desliga. Ligada já na bateria, vale a partir da próxima vez que sair da tomada.</summary>
    public static string? SetEnabled(bool on, bool? onAc, string? file = null)
    {
        var cfg = Config.Load(file);
        cfg.EconomyOnBattery = on;
        cfg.PluggedProfile = on && onAc == false ? cfg.ActiveProfile : null;
        return cfg.TrySave();
    }
}
