using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using PerfilCerto.Core;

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

    /// <summary>Muda o tipo de inicialização pelo gerenciador de serviços. A Microsoft manda não editar o registro
    /// direto (learn.microsoft.com, "Database of Installed Services"): em 25/12/2026 um serviço da ASUS desativado só
    /// no registro voltou a rodar 21 minutos depois (que a causa seja essa é hipótese). Não para o serviço: ver Stop.</summary>
    public static void SetStartType(string name, int start)
    {
        IntPtr manager = OpenSCManager(null, null, ScManagerConnect);
        if (manager == IntPtr.Zero) throw Refused(name);
        try
        {
            IntPtr service = OpenService(manager, name, ServiceChangeConfig);
            if (service == IntPtr.Zero) throw Refused(name);
            try
            {
                if (!ChangeServiceConfig(service, NoChange, (uint)start, NoChange, null, null, IntPtr.Zero, null, null, null, null))
                    throw Refused(name);
            }
            finally { CloseServiceHandle(service); }
        }
        finally { CloseServiceHandle(manager); }
    }

    private static InvalidOperationException Refused(string name)
    {
        var error = new Win32Exception(Marshal.GetLastWin32Error());        // lido antes de fechar os handles
        return new InvalidOperationException($"o Windows não deixou mudar o serviço {name}: {Files.Reason(error)}", error);
    }

    // winsvc.h
    private const uint ScManagerConnect = 0x0001, ServiceChangeConfig = 0x0002, NoChange = 0xFFFFFFFF;

    [DllImport("advapi32.dll", EntryPoint = "OpenSCManagerW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManager(string? machine, string? database, uint access);

    [DllImport("advapi32.dll", EntryPoint = "OpenServiceW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenService(IntPtr manager, string name, uint access);

    [DllImport("advapi32.dll", EntryPoint = "ChangeServiceConfigW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeServiceConfig(IntPtr service, uint type, uint start, uint errorControl, string? path,
        string? group, IntPtr tagId, string? dependencies, string? account, string? password, string? displayName);

    [DllImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr handle);
}
