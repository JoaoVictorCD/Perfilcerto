using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace PerfilCerto.Hardware;

public enum GpuRestart { Done, RebootNeeded, NotFound, Failed }

/// <summary>
/// A placa NVIDIA como dispositivo do Windows: qual é, que problema o Windows vê nela, e reiniciar só
/// ela ("desativar e ativar" do Gerenciador de Dispositivos). Para quando ela volta do modo Eco e o
/// driver não responde: em 21/12/2026 procurar hardware e reiniciar os serviços não bastou.
/// </summary>
public static class NvidiaDevice
{
    private const string DisplayClass = "{4d36e968-e325-11ce-bfc1-08002be10318}";
    private const int Disabled = 22;                  // CM_PROB_DISABLED
    private const int PnputilTimeoutMs = 20_000;

    /// <summary>O identificador da placa presente e o código de problema (0 = nenhum); null se não aparece no Windows.</summary>
    public static (string Id, int Problem)? Find()
    {
        const uint enumerator = 0x1, present = 0x100;
        if (CM_Get_Device_ID_List_SizeW(out uint size, "PCI", enumerator | present) != 0 || size == 0) return null;
        var buffer = new char[size];
        if (CM_Get_Device_ID_ListW("PCI", buffer, size, enumerator | present) != 0) return null;
        foreach (string id in new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!IsNvidia(id) || CM_Locate_DevNodeW(out uint dev, id, 0) != 0 || !IsDisplay(dev)) continue;
            return (id, CM_Get_DevNode_Status(out _, out uint problem, dev, 0) == 0 ? (int)problem : 0);
        }
        return null;
    }

    public static bool IsNvidia(string instanceId) =>
        instanceId.StartsWith(@"PCI\VEN_10DE&", StringComparison.OrdinalIgnoreCase);

    /// <summary>Exige administrador: sem ele, vai pelo agente (Elevation.Windows).</summary>
    public static GpuRestart Restart() => Elevation.Windows is { } agent ? agent.RestartGpu() : RestartHere();

    /// <summary>Quem chama não escolhe o dispositivo: só a placa NVIDIA achada aqui é reiniciada.</summary>
    public static GpuRestart RestartHere()
    {
        if (Find() is not (string id, int before)) return GpuRestart.NotFound;
        NvServices.StopAllHere();                     // com os serviços abertos o Windows pode pedir para reiniciar o PC
        var result = Pnputil("/restart-device", id);
        // Se o Windows desativou e não ativou de novo, a placa sumiria até alguém ativá-la à mão.
        if (Find() is (_, Disabled)) result = Pnputil("/enable-device", id);
        Core.Log.Info($"Reiniciar a placa NVIDIA: {result}; problema no Windows antes {before}, depois {Find()?.Problem.ToString() ?? "ausente"}");
        return result;
    }

    private static GpuRestart Pnputil(string command, string id)
    {
        string exe = Path.Combine(Environment.SystemDirectory, "pnputil.exe");
        var (code, output) = ProcessRunner.Run(exe, $"{command} \"{id}\"", PnputilTimeoutMs);
        var result = ResultOf(code);
        if (result != GpuRestart.Done) Core.Log.Info($"pnputil {command}: código {code}. {output.Trim()}");
        return result;
    }

    /// <summary>3010 e 1641 são os códigos do Windows para "feito, falta reiniciar". Nunca pedimos o /reboot.</summary>
    public static GpuRestart ResultOf(int exitCode) => exitCode switch
    {
        0 => GpuRestart.Done,
        3010 or 1641 => GpuRestart.RebootNeeded,
        _ => GpuRestart.Failed,
    };

    private static bool IsDisplay(uint dev)
    {
        const uint classGuid = 0x9;                   // CM_DRP_CLASSGUID
        var data = new byte[128];
        uint length = (uint)data.Length;
        return CM_Get_DevNode_Registry_PropertyW(dev, classGuid, out _, data, ref length, 0) == 0
               && Encoding.Unicode.GetString(data, 0, (int)length).TrimEnd('\0').Equals(DisplayClass, StringComparison.OrdinalIgnoreCase);
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_List_SizeW(out uint length, string filter, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_ListW(string filter, [Out] char[] buffer, uint length, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint dev, string id, uint flags);
    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint dev, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_DevNode_Registry_PropertyW(uint dev, uint property, out uint type,
        [Out] byte[] buffer, ref uint length, uint flags);
}
