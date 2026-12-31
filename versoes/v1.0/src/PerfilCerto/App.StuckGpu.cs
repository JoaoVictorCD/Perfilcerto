using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using PerfilCerto.App.UI;
using PerfilCerto.Core;
using PerfilCerto.Hardware;

namespace PerfilCerto.App;

/// <summary>A placa NVIDIA travada: conferir no Windows, avisar e não deixar o notebook suspenso com ela ligada (ver StuckGpu).</summary>
public partial class App
{
    private readonly StuckGpu _stuckGpu = new();      // só na thread da janela
    private LidWatch? _lid;
    private const int LidSettleMs = 500, WorkingCheckMs = 100;
    private long _suspendedAt;                        // Environment.TickCount64 do aviso de suspensão; 0 = acordado
    private bool _checkingGpu;
    private bool _askedToHibernate;                   // uma vez por fechamento: ao acordar de tampa fechada, não insiste

    /// <summary>O que dizer na aba Monitor; null = a placa não está travada.</summary>
    public string? StuckGpuText => _gpu is { Hung: true } ? StuckGpu.HungText
        : !_stuckGpu.Confirmed ? null
        : _stuckGpu.State == GpuPresence.StillThere ? StuckGpu.StillThereText : StuckGpu.FailedText;

    private void StartGpuWatch()
    {
        if (!TestedModel.WritesAllowed) return;       // nos outros o PerfilCerto não usa o modo Eco
        Profiles.SleepSoon = SleepSoon;
        _lid = new LidWatch(() =>
        {
            _askedToHibernate = false;
            ProtectClosedLid(DateTime.UtcNow);
        });
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnScreensChanged;
    }

    private void StopGpuWatch()
    {
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnScreensChanged;
        _lid?.Dispose();
        _lid = null;
    }

    private void OnScreensChanged(object? sender, EventArgs e) => RecheckClosedLid();

    /// <summary>Saiu o carregador ou o monitor com a tampa já fechada: o que impedia de hibernar pode ter acabado.</summary>
    public void RecheckClosedLid()
    {
        var askedAt = DateTime.UtcNow;
        Dispatcher.BeginInvoke(new Action(async () =>
        {
            if (_lid is not { Closed: true }) return;
            await Task.Delay(LidSettleMs);            // ao abrir a tampa, a tela pode mudar antes de chegar o aviso dela
            if (_lid is { Closed: true }) ProtectClosedLid(askedAt);
        }));
    }

    /// <summary>Sair e abrir de novo, ou atualizar, não pode recomeçar as tentativas com a mesma placa travada.</summary>
    private static void RememberGaveUp()
    {
        var cfg = Config.Load();
        cfg.GpuGaveUpAt = DateTime.UtcNow;
        if (cfg.TrySave() is string problem) Log.Info($"A desistência da placa não foi gravada: {problem}");
    }

    private bool SleepSoon()
    {
        long at = Interlocked.Read(ref _suspendedAt);
        TimeSpan? suspended = at == 0 ? null : TimeSpan.FromMilliseconds(Environment.TickCount64 - at);
        return SleepGuard.Soon(_lid?.ClosedFor, suspended, () => Hibernation.LidActs(Battery.OnAc() == true), ExternalScreen.InUse);
    }

    private GpuPresence ReadGpuPresence() =>
        _gpu is { Hung: true } ? GpuPresence.Failed : StuckGpu.Judge(_gpu is { Parked: true }, NvidiaDevice.Find()?.Problem, () => GpuEco.IsOn(_asus));

    /// <summary>Chamado a cada minuto, depois de cada troca e quando a energia muda, na thread da janela.</summary>
    private async Task CheckStuckGpu()
    {
        if (!TestedModel.WritesAllowed || _checkingGpu || TestRunning || SwitchingNow) return;
        _checkingGpu = true;
        GpuPresence state;
        try { state = await Task.Run(ReadGpuPresence); }
        finally { _checkingGpu = false; }
        if (TestRunning || SwitchingNow) return;      // uma troca começou no meio: a leitura já não vale
        bool before = _stuckGpu.Confirmed;
        _stuckGpu.Observe(state, DateTime.UtcNow);
        if (_stuckGpu.Confirmed != before)
            Log.Info(before ? "A placa NVIDIA não aparece mais travada no Windows" : $"Placa NVIDIA travada no Windows ({state})");
        bool? onAc = Battery.OnAc();
        if (!_stuckGpu.ShouldNotify(onAc, DateTime.UtcNow) || !UserNotice.CanShow()) return;
        _stuckGpu.MarkNotified(onAc, DateTime.UtcNow);
        string text = _gpu is { Hung: true } ? StuckGpu.HungText
            : StuckGpu.NotifyText + (Hibernation.Allowed() ? "" : StuckGpu.NoHibernationText);
        Tray.Notify(StuckGpu.NotifyTitle, text, onClick: ShowMainWindow);
    }

    /// <summary>O Windows congela os programas segundos depois de a tampa fechar: decide e pede na hora, sem perguntar
    /// nada à BIOS. Só espera a placa terminar de desligar ou religar: hibernar no meio disso a travou em 30/12/2026.</summary>
    private void ProtectClosedLid(DateTime askedAt)
    {
        bool wasStillThere = _stuckGpu is { Suspected: true, State: GpuPresence.StillThere };
        Task.Run(() =>
        {
            try
            {
                while (GpuEco.Working && StuckGpu.StillWanted(askedAt, DateTime.UtcNow, _lid is { Closed: true })) Thread.Sleep(WorkingCheckMs);
                if (GpuEco.Working)
                {
                    Log.Info("Tampa fechada com a placa NVIDIA sendo desligada ou religada: o PerfilCerto não pede para hibernar agora");
                    return;
                }
                bool? onAc = Battery.OnAc();
                bool otherScreen = ExternalScreen.InUse();
                if (onAc == true && otherScreen) _askedToHibernate = false;     // voltou a trabalhar sem abrir a tampa
                if (!StuckGpu.ShouldHibernate(NvidiaDevice.Find()?.Problem, wasStillThere, onAc,
                                              Hibernation.LidSleeps(onAc == true), otherScreen)) return;
                if (!Hibernation.Allowed())
                {
                    Log.Info("Tampa fechada com a placa NVIDIA travada, mas a hibernação está desligada neste Windows: ele vai suspender");
                    return;
                }
                if (!StuckGpu.StillWanted(askedAt, DateTime.UtcNow, _lid is { Closed: true }))
                {
                    Log.Info("A tampa já abriu ou o pedido de hibernar atrasou: não vale mais");
                    return;
                }
                if (Interlocked.Exchange(ref _askedToHibernate, true)) return;
                Log.Info("Tampa fechada com a placa NVIDIA travada: pedindo para hibernar em vez de suspender");
                Log.Flush();
                Hibernation.Enter();
                Log.Info("De volta depois do pedido de hibernar");
            }
            catch (Win32Exception ex)
            {
                Log.Error($"O Windows não hibernou (código {ex.NativeErrorCode})", ex);
                Dispatcher.BeginInvoke(new Action(() => Tray.Notify("O notebook não hibernou",
                    $"A placa NVIDIA está travada e o Windows recusou hibernar (código {ex.NativeErrorCode}). Reinicie antes de guardar o notebook.")));
            }
        });
    }
}
