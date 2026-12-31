using System;

namespace PerfilCerto.Core;

/// <summary>
/// O notebook está para dormir? Então a placa dedicada não é desligada nem religada. Em 30/12/2026 a tampa fechou,
/// 4 s depois o modo Eco começou a desligar a placa e o Windows hibernou no meio; na volta, ela não religou, e nem o
/// Windows conseguiu reiniciar. Aqui fica só a decisão, sem hardware nem tela.
/// </summary>
public static class SleepGuard
{
    /// <summary>Logo depois de fechar a tampa ou de o Windows avisar que vai suspender, espera, mesmo com outra tela em uso.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(30);

    /// <param name="lidClosedFor">Há quanto tempo a tampa está fechada; null = aberta, ou o Windows não disse.</param>
    /// <param name="suspendedFor">Há quanto tempo o Windows avisou que vai suspender, sem ter avisado a volta.</param>
    /// <param name="lidActs">Fechar a tampa faz alguma coisa (suspender, hibernar ou desligar)?</param>
    /// <param name="otherScreen">Há outra tela em uso? A pessoa pode ter acordado o notebook e estar trabalhando nela.</param>
    public static bool Soon(TimeSpan? lidClosedFor, TimeSpan? suspendedFor, Func<bool> lidActs, Func<bool> otherScreen) =>
        suspendedFor < Settle
        || (lidClosedFor is TimeSpan closed && lidActs() && (closed < Settle || !otherScreen()));
}
