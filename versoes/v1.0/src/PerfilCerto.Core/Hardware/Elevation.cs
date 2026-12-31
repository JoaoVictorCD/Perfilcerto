using System;
using System.Collections.Generic;
using System.Security.Principal;

namespace PerfilCerto.Hardware;

/// <summary>Chamadas à BIOS da ASUS (ATKACPI): um pedido de bytes, uma resposta de 16 bytes.</summary>
public interface IAcpiPort
{
    byte[] Call(byte[] request);
}

/// <summary>Os ajustes de clock da placa NVIDIA (a NVML só aceita com administrador).</summary>
public interface IGpuClockWriter
{
    void SetOffset(int clockType, int mhz);
    void LockMaxClock(int maxMhz);
    void ResetLockedClock();
}

/// <summary>Planos de energia, serviços (NVIDIA e ASUS), "procurar hardware" e ponto de restauração: escritas no Windows.</summary>
public interface ISystemWriter
{
    bool PowerActivate(Guid scheme);
    bool PowerWrite(Guid scheme, Guid setting, int value);
    Guid? PowerCreate(string name);
    RescanResult RescanDevices();
    /// <summary>Reinicia a placa NVIDIA (só ela) como dispositivo do Windows.</summary>
    GpuRestart RestartGpu();
    void NvServicesStop();
    void NvServicesRestart();
    /// <summary>Desativa os serviços de AsusServices.Safe; devolve o tipo de inicialização de antes.</summary>
    Dictionary<string, int> AsusServicesDisable();
    void AsusServicesRestore(IReadOnlyDictionary<string, int> before);
    /// <summary>Grava (ou apaga, com null) um dos poucos valores de máquina dos ajustes do Windows (AgentPolicy.CheckMachineValue).</summary>
    void MachineValue(string subKey, string name, int? value);
    /// <summary>Cria o ponto de restauração do Windows, sem argumentos: o texto e o tipo são fixos.</summary>
    RestorePointResult CreateRestorePoint();
}

/// <summary>
/// Quem faz o que exige administrador. Com administrador (o agente, ou o programa aberto
/// como administrador), cada classe de Hardware faz a chamada direto e estes campos ficam
/// nulos. Sem administrador (a janela), eles apontam para o agente do PerfilCerto, que faz a
/// chamada e devolve o resultado (ver Core/Agent).
/// </summary>
public static class Elevation
{
    public static bool IsAdmin { get; } = CheckAdmin();

    public static IAcpiPort? Acpi { get; private set; }
    public static IGpuClockWriter? Gpu { get; private set; }
    public static ISystemWriter? Windows { get; private set; }

    /// <summary>Daqui em diante, as chamadas de administrador vão para o agente.</summary>
    public static void UseAgent<T>(T agent) where T : IAcpiPort, IGpuClockWriter, ISystemWriter
    {
        Acpi = agent;
        Gpu = agent;
        Windows = agent;
    }

    private static bool CheckAdmin()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception) { return false; }
    }
}
