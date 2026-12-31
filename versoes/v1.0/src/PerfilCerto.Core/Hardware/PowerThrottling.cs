using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace PerfilCerto.Hardware;

/// <summary>
/// Desliga o "modo de eficiência" (EcoQoS) do Windows durante os testes. Com a janela do
/// PerfilCerto escondida na bandeja, o Windows 11 pode tratar o programa como tarefa de
/// fundo e prender as threads de carga em núcleos lentos: a medição sai errada (foi o que
/// invalidou a curva da CPU de 14/12, com o clock alto e um quinto do trabalho).
/// </summary>
public sealed class PowerThrottling : IDisposable
{
    private const int ProcessPowerThrottling = 4, ThreadPowerThrottling = 3;
    private const uint ExecutionSpeed = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct State
    {
        public uint Version, ControlMask, StateMask;
    }

    /// <summary>Enquanto o objeto existir, o processo inteiro roda sem EcoQoS.</summary>
    public static PowerThrottling Off()
    {
        SetProcess(ExecutionSpeed, 0);
        return new PowerThrottling();
    }

    /// <summary>Tira a thread atual do EcoQoS (as threads de carga chamam isto ao começar).</summary>
    public static void OffForCurrentThread()
    {
        var s = new State { Version = 1, ControlMask = ExecutionSpeed, StateMask = 0 };
        try { SetThreadInformation(GetCurrentThread(), ThreadPowerThrottling, ref s, (uint)Marshal.SizeOf<State>()); }
        catch (EntryPointNotFoundException) { }
    }

    /// <summary>Devolve a decisão ao Windows.</summary>
    public void Dispose() => SetProcess(0, 0);

    private static void SetProcess(uint control, uint state)
    {
        var s = new State { Version = 1, ControlMask = control, StateMask = state };
        try { SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, ref s, (uint)Marshal.SizeOf<State>()); }
        catch (EntryPointNotFoundException) { }
    }

    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(IntPtr process, int infoClass, ref State info, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetThreadInformation(IntPtr thread, int infoClass, ref State info, uint size);
}

/// <summary>Stuck = o Windows não terminou de procurar: algum aparelho prendeu a busca.</summary>
public enum RescanResult { Done, Failed, Stuck }

/// <summary>"Procurar alterações de hardware", como no Gerenciador de Dispositivos.</summary>
public static class DeviceRescan
{
    /// <summary>Religar a placa inteira levou de 7 a 15 s (registros de 22 a 30/12/2026); a busca é só uma parte.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LimitSlack = TimeSpan.FromSeconds(5);
    private static readonly object Gate = new();
    private static Search? _current;

    private sealed record Search(Thread Thread, long Start)
    {
        public bool Ok { get; set; }
    }

    /// <summary>Exige administrador: sem ele, vai pelo agente (Elevation.Windows).</summary>
    public static RescanResult Run() => Elevation.Windows is { } agent ? agent.RescanDevices() : RunLimited();

    /// <summary>
    /// Uma busca por vez, com limite de espera; quem chega no meio espera a que já está em curso, até o limite dela. A
    /// chamada do Windows não pode ser cancelada: se prender, a thread fica com ela, e ninguém começa outra até ela
    /// terminar. Repetir só empilharia pedidos (visto em 30/12/2026).
    /// </summary>
    public static RescanResult RunLimited() => RunLimited(RunHere, Limit);

    public static RescanResult RunLimited(Func<bool> rescan, TimeSpan limit)
    {
        Search search;
        lock (Gate)
        {
            if (_current is { Thread.IsAlive: true } running) search = running;
            else
            {
                Search? mine = null;
                mine = new Search(new Thread(() => mine!.Ok = rescan()) { IsBackground = true, Name = "procurar-hardware" },
                                  Environment.TickCount64);
                mine.Thread.Start();
                _current = search = mine;
            }
        }
        long asked = Environment.TickCount64;
        var left = limit - TimeSpan.FromMilliseconds(asked - search.Start);
        if (left < TimeSpan.Zero) left = TimeSpan.Zero;
        if (search.Thread.Join(left)) return search.Ok ? RescanResult.Done : RescanResult.Failed;
        return TimedOut(TimeSpan.FromMilliseconds(Environment.TickCount64 - asked), left);
    }

    /// <summary>O tempo acabou. Muito além do limite, o notebook dormiu no meio: não prova que a busca prendeu.</summary>
    public static RescanResult TimedOut(TimeSpan elapsed, TimeSpan limit) =>
        elapsed > limit + LimitSlack ? RescanResult.Failed : RescanResult.Stuck;

    private static bool RunHere()
    {
        try
        {
            return CM_Locate_DevNodeW(out uint root, null, 0) == 0 && CM_Reenumerate_DevNode(root, 0) == 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint devInst, string? deviceId, uint flags);
    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Reenumerate_DevNode(uint devInst, uint flags);
}
