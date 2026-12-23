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
    private const int PowerDataBytes = 56;            // CM_POWER_DATA (winnt.h): 14 campos de 4 bytes
    private const uint BinaryProperty = 0x1003;       // DEVPROP_TYPE_BINARY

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

    private static string? _sleepId;                  // procurar a placa custa mais que ler o estado dela

    /// <summary>
    /// O Windows pôs a placa para dormir (D1 a D3)? A resposta é a que o Windows guarda. A Microsoft não
    /// documenta que ler isto não acorda a placa; medido em 22/12/2026: seguiu dormindo com uma leitura a
    /// cada 0,1 s. Sem resposta = false (o SensorMonitor ainda espaça a leitura que demora).
    /// </summary>
    public static bool IsAsleep()
    {
        string? id = _sleepId ??= Find()?.Id;
        if (id is null) return false;
        var data = new byte[PowerDataBytes];
        uint length = (uint)data.Length;
        var key = PowerDataKey;
        if (CM_Locate_DevNodeW(out uint dev, id, 0) == 0
            && CM_Get_DevNode_PropertyW(dev, ref key, out uint type, data, ref length, 0) == 0
            && type == BinaryProperty)
            return AsleepIn(data.AsSpan(0, (int)Math.Min(length, (uint)data.Length)));
        _sleepId = null;                              // a placa saiu (modo Eco) ou voltou com outro identificador
        return false;
    }

    /// <summary>O estado em CM_POWER_DATA: 0 = desconhecido, 1 = D0 (acordada), 2 a 4 = D1 a D3 (dormindo).</summary>
    public static bool AsleepIn(ReadOnlySpan<byte> powerData) =>
        powerData.Length >= 8 && BitConverter.ToInt32(powerData[4..8]) is >= 2 and <= 4;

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
    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid Set;
        public uint Id;
    }

    // DEVPKEY_Device_PowerData (devpkey.h)
    private static readonly PropertyKey PowerDataKey = new() { Set = new("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 32 };

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_DevNode_PropertyW(uint dev, ref PropertyKey key, out uint type,
        [Out] byte[] buffer, ref uint length, uint flags);
    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint dev, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_DevNode_Registry_PropertyW(uint dev, uint property, out uint type,
        [Out] byte[] buffer, ref uint length, uint flags);
}
