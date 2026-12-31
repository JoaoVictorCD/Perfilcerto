using System;
using System.Collections.Generic;

namespace PerfilCerto.Hardware;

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
