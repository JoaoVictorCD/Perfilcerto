using System;
using System.Threading;
using System.Threading.Tasks;
using PerfilCerto.Core;
using PerfilCerto.Hardware;

namespace PerfilCerto.App;

/// <summary>Tomada, bateria e suspensão: o que reaplicar e a troca automática de perfil.</summary>
public partial class App
{
    // A BIOS pode esquecer o limite de carga: reaplica ao acordar, ao mudar a fonte de energia e ao desligar.
    // O Windows avisa a mesma troca duas ou três vezes seguidas: só a última, 2 s depois, reaplica.
    private CancellationTokenSource? _powerPending;
    private readonly object _plugGate = new();
    private long _powerChangedAt = Environment.TickCount64;

    private void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        Interlocked.Exchange(ref _powerChangedAt, Environment.TickCount64);
        if (e.Mode == Microsoft.Win32.PowerModes.Suspend)
        {
            Interlocked.Exchange(ref _suspendedAt, Environment.TickCount64);
            return;
        }
        if (e.Mode == Microsoft.Win32.PowerModes.Resume) Interlocked.Exchange(ref _suspendedAt, 0);
        if (e.Mode == Microsoft.Win32.PowerModes.StatusChange) RecheckClosedLid();      // sem esperar a BIOS assentar
        ReactToPower(e.Mode == Microsoft.Win32.PowerModes.Resume ? "ao acordar" : "tomada ligada ou desligada");
    }

    private void ReactToPower(string reason)
    {
        var pending = new CancellationTokenSource();
        Interlocked.Exchange(ref _powerPending, pending)?.Cancel();
        Task.Run(async () =>
        {
            try { await Task.Delay(TimeSpan.FromSeconds(2), pending.Token); }
            catch (OperationCanceledException) { return; }
            Battery.Apply(_asus, reason);
            _ = Dispatcher.BeginInvoke(new Action(() => Window?.RefreshBattery()));     // a BIOS pode ter recusado
            await Task.Delay(TimeSpan.FromSeconds(3));                  // a BIOS assenta antes
            // Trocar de perfil já grava as curvas de ventoinha
            if (!await await Dispatcher.InvokeAsync(() => FollowPlug(reason))) Profiles.ReapplyFans(reason);
            _ = Dispatcher.BeginInvoke(new Action(() =>
            {
                _ = CheckStuckGpu();
                _ = OfferPlugSwitch();
            }));
        });
        Dispatcher.BeginInvoke(new Action(() => Window?.RefreshBattery()));
    }

    private bool SwitchingNow => _switchingTo is not null || Profiles.Switching;

    /// <summary>
    /// Economia ao sair da tomada e o perfil de antes na volta, se a opção estiver ligada. Chamado na thread da
    /// janela. Durante um teste ou outra troca não faz nada: a conferência de cada minuto troca depois que terminar.
    /// </summary>
    /// <param name="quiet">Sem aviso na tela se a configuração não gravar (só o log).</param>
    /// <returns>true = trocou de perfil.</returns>
    private async Task<bool> FollowPlug(string reason, bool quiet = false)
    {
        if (TestRunning || SwitchingNow || await Task.Run(SleepSoon)) return false;     // de tampa fechada, espera ela abrir
        if (TestRunning || SwitchingNow) return false;
        bool? onAc = Battery.OnAc();
        var (switchTo, problem) = await Task.Run(() => { lock (_plugGate) return PlugSwitch.Advance(onAc, SwitchingNow); });
        if (problem is not null && !quiet) Tray.Notify("O perfil não foi trocado", problem);
        if (switchTo is null || SwitchingNow || TestRunning) return false;      // uma escolha feita neste instante vale mais
        string why = onAc == true ? "De volta à tomada" : "Fora da tomada";
        Log.Info($"{why}: trocando para {switchTo} ({reason})");
        var r = await SwitchProfile(switchTo);
        if (onAc == true && r.Postponed) Profiles.ForgetPending();     // o perfil da tomada continua guardado, e isto se repete
        // Na volta, esquece o perfil guardado. Não trocou por causa de um teste: guarda, e a conferência de cada
        // minuto tenta de novo; por outro motivo, o aviso já apareceu, e insistir só o repetiria.
        if (onAc == true && !r.Postponed && (r.Applied || !TestRunning)) await Task.Run(() => PlugSwitch.Finish());
        if (r.Applied && r.Warnings.Count == 0)        // com aviso, o próprio aviso aparece
            Tray.Notify($"{ProfileNames.Display(switchTo)} ativo", $"{why}: o perfil foi trocado sozinho. Dá para mudar isso na aba Bateria.");
        return r.Applied;
    }

    /// <summary>De minuto em minuto: a troca que um teste ou a tampa fechada adiou, ou o modo Eco que ficou por terminar.</summary>
    private async Task CatchUp()
    {
        if (await FollowPlug("conferência de cada minuto", quiet: true)) return;
        if (Profiles.Pending is null || TestRunning || SwitchingNow || await Task.Run(SleepSoon)) return;
        if (Profiles.Pending is not string name || TestRunning || SwitchingNow) return;
        Log.Info($"Terminando a troca para {name}, que a tampa fechada adiou");
        await SwitchProfile(name);
    }

    /// <summary>Apresenta a troca automática, uma única vez (PlugSwitch.TakeOffer). Chamado na thread da janela.
    /// Com a tela bloqueada ou um jogo em tela cheia, espera: a conferência de cada minuto tenta de novo.</summary>
    private async Task OfferPlugSwitch()
    {
        if (TestRunning || SwitchingNow || _stuckGpu.Suspected) return;     // dois avisos juntos, um some: o da placa vale mais
        bool? onAc = Battery.OnAc();
        bool offer = await Task.Run(() =>
        {
            lock (_plugGate)
                return PlugSwitch.TakeOffer(onAc,
                    cfg => TestedModel.CanApply(ProfileNames.Economia, cfg.Source) && cfg.CanChoose(ProfileNames.Economia),
                    UserNotice.CanShow);
        });
        if (!offer) return;
        Log.Info("Aviso da troca ao sair da tomada enviado ao Windows (só uma vez)");
        Tray.Notify("Notebook na bateria",
            "O PerfilCerto pode trocar sozinho para o Economia ao sair da tomada e voltar ao perfil de antes quando ela é ligada. Clique aqui para escolher.",
            onClick: () =>
            {
                ShowMainWindow();
                Window?.OpenBattery();
            });
    }
}
