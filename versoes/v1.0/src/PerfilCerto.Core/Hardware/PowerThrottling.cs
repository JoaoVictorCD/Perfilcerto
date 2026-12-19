using System;
using System.Runtime.InteropServices;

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

/// <summary>"Procurar alterações de hardware", como no Gerenciador de Dispositivos.</summary>
public static class DeviceRescan
{
    /// <summary>Exige administrador: sem ele, vai pelo agente (Elevation.Windows).</summary>
    public static bool Run() => Elevation.Windows is { } agent ? agent.RescanDevices() : RunHere();

    public static bool RunHere()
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
