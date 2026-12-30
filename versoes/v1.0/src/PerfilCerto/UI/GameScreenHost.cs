using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using MacShell;
using PerfilCerto.Core;
using PerfilCerto.Core.Agent;
using Screen = System.Windows.Forms.Screen;

namespace PerfilCerto.App.UI;

/// <summary>
/// Quando a tela do jogo aparece: com um jogo reconhecido na frente, ou pelo atalho em qualquer programa. Só
/// mede enquanto está visível. Tudo roda na thread da janela, menos as leituras.
/// </summary>
internal sealed class GameScreenHost : IDisposable
{
    public const string Shortcut = "Ctrl+Shift+F10";
    private const int HotkeyId = 0x5043;
    private const int QuietTicksToReset = 3;                  // 3 leituras sem quadro novo: o jogo parou ou está carregando

    private readonly SensorMonitor _sensors;
    private readonly Func<int, long[]>? _readFrames;          // null = sem o agente
    private readonly Func<FontFamily> _font;
    private readonly GameWindowNative.WinEvent _onForeground; // em campo: o Windows guarda o ponteiro
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Jogos _games = new();
    private readonly FrameStats _stats = new();
    private GameScreenOptions _options;
    private Hardware.CpuSensors? _cores;
    private IntPtr _hook;
    private HwndSource? _messages;
    private GameScreen? _window;
    private int _target;                                      // o programa medido; 0 = nenhum
    private readonly GameScreenChoice _choice = new();
    private IntPtr _gameWindow;
    private int _hz;
    private int _quiet;
    private bool _reading;
    private volatile string? _frameProblem;                   // escrito pela leitura, em outra thread
    private string? _shortcutProblem;

    public GameScreenHost(SensorMonitor sensors, Func<int, long[]>? readFrames, Func<FontFamily> font, GameScreenOptions options)
    {
        (_sensors, _readFrames, _font, _options) = (sensors, readFrames, font, options);
        _onForeground = (_, _, _, _, _, _, _) => Follow();
        _timer.Tick += async (_, _) => await Tick();
    }

    private bool Showing => _target != 0;

    /// <summary>À vista, ou escondida pela pessoa num programa ainda aberto: a cópia só com o ícone não saberia dessa
    /// escolha e a mostraria de novo.</summary>
    public bool InUse => Showing || (_choice.HiddenFor != 0 && IsOpen(_choice.HiddenFor));

    /// <summary>O que não está funcionando, para a tela de opções; null = tudo certo.</summary>
    public string? Problem
    {
        get
        {
            string? frames = _readFrames is not null ? _frameProblem
                : Hardware.Elevation.IsAdmin ? "o PerfilCerto está aberto como administrador. Saia dele e abra pelo atalho, sem administrador."
                : "o agente do PerfilCerto não abriu. Saia do PerfilCerto, abra de novo e aceite a confirmação do Windows.";
            string text = string.Join(" ", new[] { _shortcutProblem, frames is null ? null : "Sem FPS: " + frames }.OfType<string>());
            return text.Length > 0 ? text : null;
        }
    }

    private static bool IsOpen(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return true;
        }
        catch (ArgumentException) { return false; }           // já fechou
    }

    public void Apply(GameScreenOptions options)
    {
        _options = options;
        if (!options.On(GameScreenOptions.Enabled))
        {
            Stop();
            return;
        }
        Start();
        _window?.Apply(options);
        Follow();
    }

    private void Start()
    {
        if (_messages is not null) return;
        _messages = new HwndSource(new HwndSourceParameters("PerfilCerto - atalho do jogo") { ParentWindow = new IntPtr(-3) });     // HWND_MESSAGE
        _messages.AddHook(OnMessage);
        _shortcutProblem = GameWindowNative.RegisterShortcut(_messages.Handle, HotkeyId) ? null
            : $"O atalho {Shortcut} já é de outro programa: a tela aparece sozinha nos jogos, mas não dá para escondê-la pelo teclado.";
        _hook = GameWindowNative.HookForeground(_onForeground);
        if (_hook == IntPtr.Zero) _shortcutProblem = "O Windows não avisa quando um jogo abre. Desligue e ligue a opção para tentar de novo.";
        if (_shortcutProblem is not null) Log.Info("Tela do jogo: " + _shortcutProblem);
    }

    private void Stop()
    {
        Hide();
        if (_hook != IntPtr.Zero) GameWindowNative.Unhook(_hook);
        _hook = IntPtr.Zero;
        if (_messages is not null)
        {
            GameWindowNative.UnregisterShortcut(_messages.Handle, HotkeyId);
            _messages.Dispose();
        }
        _messages = null;
        _shortcutProblem = _frameProblem = null;
        _choice.Forget();
    }

    private IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg != GameWindowNative.WmHotkey || w.ToInt64() != HotkeyId) return IntPtr.Zero;
        handled = true;
        Janelas.ProgramaReal(GameWindowNative.GetForegroundWindow(), out uint pid);
        _choice.Toggle(_target, Showing && IsGame(Janelas.CaminhoDaJanela(_gameWindow)), (int)pid);
        Follow();
        return IntPtr.Zero;
    }

    private bool IsGame(string? path) => path is not null && _games.Reconhece(path);

    /// <summary>Confere o programa da frente e mostra ou esconde.</summary>
    private void Follow()
    {
        if (_messages is null) return;
        var front = GameWindowNative.GetForegroundWindow();
        string? path = Janelas.ProgramaReal(front, out uint process);
        int pid = (int)process;
        if (pid == 0) return;                                 // o Windows está trocando de janela: outro aviso vem a seguir
        if (_choice.Wanted(pid, () => IsGame(path))) Show(pid, front);
        else Hide();
    }

    private void Show(int pid, IntPtr game)
    {
        _gameWindow = game;
        if (_target == pid)
        {
            FollowMonitor();
            return;
        }
        _target = pid;
        _stats.Reset();
        _quiet = 0;
        _cores ??= new Hardware.CpuSensors(cores: true);
        _window ??= new GameScreen(_options, _font());
        FollowMonitor();
        Log.Info($"Tela do jogo: aberta no programa {pid}, tela de {_hz} Hz");
        _timer.Start();
        _ = Tick();
    }

    /// <summary>A cada leitura: o jogo pode mudar a resolução, ir para outro monitor ou se pôr na frente sem o Windows avisar.</summary>
    private void FollowMonitor()
    {
        var screen = Screen.FromHandle(_gameWindow);
        _hz = GameWindowNative.RefreshHz(screen);
        _window?.MoveTo(screen);
    }

    private void Hide()
    {
        if (_target == 0) return;
        _target = 0;
        _timer.Stop();
        _window?.Close();                                     // devolve a memória da janela; o próximo jogo cria outra
        _window = null;
        if (_readFrames is { } read) _ = Task.Run(() => TryRead(read, 0));       // o agente para já, sem esperar os 10 s
    }

    private async Task Tick()
    {
        if (_reading || _target == 0 || _cores is not { } cores) return;
        _reading = true;
        try
        {
            int pid = _target;
            var (reading, reasons, core, times) = await Task.Run(() =>
            {
                cores.Sample();
                return (_sensors.Sample(), _sensors.GpuClockReasons(), cores.BusiestCore(),
                        _readFrames is { } read ? TryRead(read, pid) : null);
            });
            if (pid != _target) return;                       // trocou de jogo ou escondeu durante a leitura
            if (times is { Length: > 0 }) { _quiet = 0; _stats.Add(times); }
            else if (++_quiet >= QuietTicksToReset) _stats.Reset();
            FollowMonitor();
            var frames = _stats.Numbers();
            string limit = GameLimit.Describe(new LimitInput(reading.GpuUtil, reasons, core, frames?.Fps, _hz, reading.Vram));
            _window!.Update(GameScreenText.Rows(_options, reading, frames, limit), frames?.RecentMs ?? []);
            if (!_window.IsVisible) _window.Show();
        }
        catch (Exception ex)                                  // borda: relógio da tela; um erro não pode derrubar o programa no meio do jogo
        {
            Log.Error("Tela do jogo: a leitura falhou", ex);
            Hide();
        }
        finally { _reading = false; }
    }

    /// <summary>null = sem quadros agora. O motivo vai uma vez para o registro; a tela mostra "sem dado".</summary>
    private long[]? TryRead(Func<int, long[]> read, int pid)
    {
        try
        {
            var times = read(pid);
            if (pid != 0) _frameProblem = null;
            return times;
        }
        catch (AgentException ex)
        {
            if (_frameProblem != ex.Message) Log.Info("Tela do jogo: sem FPS: " + ex.Message);
            _frameProblem = ex.Message;
            return null;
        }
    }

    public void Dispose()
    {
        Stop();
        _cores?.Dispose();
        _cores = null;
    }
}
