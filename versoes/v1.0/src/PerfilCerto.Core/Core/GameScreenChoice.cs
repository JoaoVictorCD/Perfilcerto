using System;

namespace PerfilCerto.Core;

/// <summary>
/// Em qual programa a tela do jogo aparece: num jogo reconhecido, ou onde a pessoa pedir pelo atalho. O que ela
/// decidiu vale para aquele programa, até ela pedir de novo.
/// </summary>
public sealed class GameScreenChoice
{
    private int _askedFor;

    /// <summary>O programa em que a pessoa escondeu a tela; 0 = nenhum.</summary>
    public int HiddenFor { get; private set; }

    /// <summary>O atalho: esconde a tela que está à vista, ou a mostra no programa da frente.</summary>
    /// <param name="shown">O programa com a tela à vista; 0 = nenhum.</param>
    /// <param name="shownIsGame">Só num jogo é preciso lembrar que ela foi escondida: nos outros, ela não volta sozinha.</param>
    public void Toggle(int shown, bool shownIsGame, int front) =>
        (HiddenFor, _askedFor) = shown == 0 ? (0, front) : (shownIsGame ? shown : 0, 0);

    public bool Wanted(int pid, Func<bool> isGame) =>
        pid != 0 && pid != Environment.ProcessId && pid != HiddenFor && (pid == _askedFor || isGame());

    public void Forget() => HiddenFor = _askedFor = 0;
}
