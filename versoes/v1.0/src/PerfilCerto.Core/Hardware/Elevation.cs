using System;
using System.Security.Principal;

namespace PerfilCerto.Hardware;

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
