using System;

namespace PerfilCerto.Hardware;

/// <summary>Serviços da NVIDIA que o G-Helper para antes de desligar a placa
/// dedicada (modo Eco) e reinicia ao religar. Pela API de serviços do Windows,
/// sem abrir o PowerShell.</summary>
public static class NvServices
{
    public static readonly string[] Names = { "NvContainerLocalSystem", "NVDisplay.ContainerLocalSystem" };

    // Parar e iniciar serviços exige administrador: sem ele, vai pelo agente (Elevation.Windows).
    public static void StopAll()
    {
        if (Elevation.Windows is { } agent) agent.NvServicesStop();
        else StopAllHere();
    }

    public static void RestartAll()
    {
        if (Elevation.Windows is { } agent) agent.NvServicesRestart();
        else RestartAllHere();
    }

    /// <summary>Para os dois serviços ao mesmo tempo (um atrás do outro levava ~10 s no TUF F16).</summary>
    public static void StopAllHere() =>
        System.Threading.Tasks.Parallel.ForEach(Names, n => ServiceControl.Stop(n));

    public static void RestartAllHere()
    {
        for (int i = Names.Length - 1; i >= 0; i--)
        {
            ServiceControl.Stop(Names[i]);
            ServiceControl.Start(Names[i]);
        }
    }
}
