using System;
using System.ServiceProcess;

namespace PerfilCerto.Hardware;

/// <summary>Serviços da NVIDIA que o G-Helper para antes de desligar a placa
/// dedicada (modo Eco) e reinicia ao religar. Pela API de serviços do Windows,
/// sem abrir o PowerShell.</summary>
public static class NvServices
{
    public static readonly string[] Names = { "NvContainerLocalSystem", "NVDisplay.ContainerLocalSystem" };

    /// <summary>Para os dois serviços ao mesmo tempo (um atrás do outro levava ~10 s no TUF F16).</summary>
    public static void StopAll() =>
        System.Threading.Tasks.Parallel.ForEach(Names, Stop);

    public static void RestartAll()
    {
        for (int i = Names.Length - 1; i >= 0; i--)
        {
            Stop(Names[i]);
            Start(Names[i]);
        }
    }

    private static void Stop(string name)
    {
        try
        {
            using var sc = new ServiceController(name);
            if (sc.Status is ServiceControllerStatus.Stopped or ServiceControllerStatus.StopPending) return;
            sc.Stop();
            sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(8));
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ServiceProcess.TimeoutException) { }
    }

    private static void Start(string name)
    {
        try
        {
            using var sc = new ServiceController(name);
            if (sc.Status == ServiceControllerStatus.Running) return;
            sc.Start();
            sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(8));
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ServiceProcess.TimeoutException) { }
    }
}
