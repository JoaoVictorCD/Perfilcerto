using System;
using System.ServiceProcess;

namespace PerfilCerto.Hardware;

/// <summary>Parar e iniciar um serviço do Windows esperando ele chegar lá (sem PowerShell).
/// Exige administrador: quem chama já está no agente ou foi aberto como administrador.</summary>
public static class ServiceControl
{
    public static void Stop(string name, int waitSeconds = 8)
    {
        try
        {
            using var sc = new ServiceController(name);
            if (sc.Status is ServiceControllerStatus.Stopped or ServiceControllerStatus.StopPending) return;
            sc.Stop();
            sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(waitSeconds));
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ServiceProcess.TimeoutException) { }
    }

    public static void Start(string name, int waitSeconds = 8)
    {
        try
        {
            using var sc = new ServiceController(name);
            if (sc.Status == ServiceControllerStatus.Running) return;
            sc.Start();
            sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(waitSeconds));
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ServiceProcess.TimeoutException) { }
    }
}
