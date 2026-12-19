using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace PerfilCerto.Hardware;

/// <summary>
/// Planos de energia do Windows pela API oficial (powrprof.dll). A versão
/// Python chamava o powercfg.exe várias vezes por troca de perfil; aqui é uma
/// chamada direta, sem abrir nenhum programa.
/// </summary>
public static class PowerPlans
{
    /// <summary>O plano "Equilibrado" que vem com o Windows.</summary>
    public static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    public static readonly Guid SubProcessor = new("54533251-82be-4824-96c1-47b60b740d00");

    public static readonly Guid BoostMode = new("be337238-0d82-4146-a960-4f3749d470c7");
    public static readonly Guid MaxState = new("bc5038f7-23e0-4960-96da-33abaf5935ec");
    public static readonly Guid Epp = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6863");
    public static readonly Guid Epp1 = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6864");
    public static readonly Guid Sched = new("93b8b6dc-0698-4d1c-9ee4-0644e900c85d");
    public static readonly Guid SchedShort = new("bae08b81-2d5e-4688-ad6a-13243356654b");
    public static readonly Guid FreqMax = new("75b0ae3f-bce0-45a7-8c89-c9611c25e100");
    public static readonly Guid FreqMax1 = new("75b0ae3f-bce0-45a7-8c89-c9611c25e101");

    public static Guid? Active()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) != 0) return null;
        try { return Marshal.PtrToStructure<Guid>(ptr); }
        finally { LocalFree(ptr); }
    }

    // Gravar e ativar planos vai pelo agente quando a janela roda sem administrador (Elevation.Windows).
    public static bool Activate(Guid scheme) =>
        Elevation.Windows is { } agent ? agent.PowerActivate(scheme) : ActivateHere(scheme);

    public static bool ActivateHere(Guid scheme) => PowerSetActiveScheme(IntPtr.Zero, ref scheme) == 0;

    public static bool Activate(string guid) => Guid.TryParse(guid, out var g) && Activate(g);

    public static List<Guid> All()
    {
        var list = new List<Guid>();
        for (uint i = 0; ; i++)
        {
            var buf = new byte[16];
            uint size = 16;
            if (PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 16 /* ACCESS_SCHEME */, i, buf, ref size) != 0)
                break;
            list.Add(new Guid(buf));
        }
        return list;
    }

    /// <summary>Lê uma opção do processador (na tomada). null = este Windows não tem a opção.</summary>
    public static uint? ReadProcessor(Guid scheme, Guid setting)
    {
        Guid sub = SubProcessor;
        return PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out uint v) == 0 ? v : null;
    }

    public static bool Exists(string guid) => Guid.TryParse(guid, out var g) && All().Contains(g);

    /// <summary>Grava uma opção do processador, na tomada e na bateria. false = este Windows não tem a opção.</summary>
    public static bool WriteProcessor(Guid scheme, Guid setting, int value) =>
        Elevation.Windows is { } agent ? agent.PowerWrite(scheme, setting, value) : WriteProcessorHere(scheme, setting, value);

    public static bool WriteProcessorHere(Guid scheme, Guid setting, int value)
    {
        Guid sub = SubProcessor;
        uint ac = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, (uint)value);
        uint dc = PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, (uint)value);
        return ac == 0 && dc == 0;
    }

    /// <summary>As opções de CPU de um perfil (as mesmas da versão Python).</summary>
    public static List<string> WriteCpuPolicy(Guid scheme, int boost, int epp, int sched, int freqCapMhz)
    {
        var skipped = new List<string>();
        var values = new (Guid Setting, int Value, string Name)[]
        {
            (BoostMode, boost, "modo de turbo"), (MaxState, 100, "estado máximo"),
            (Epp, epp, "preferência de energia"), (Epp1, epp, "preferência de energia dos núcleos E"),
            (Sched, sched, "agendamento híbrido"), (SchedShort, sched, "agendamento de tarefas curtas"),
            (FreqMax, freqCapMhz, "clock máximo da CPU"), (FreqMax1, freqCapMhz, "clock máximo dos núcleos E"),
        };
        foreach (var (setting, value, name) in values)
            if (!WriteProcessor(scheme, setting, value) && !(value == 0 && (setting == FreqMax || setting == FreqMax1)))
                skipped.Add(name);
        if (Active() == scheme) Activate(scheme);   // reaplica para valer na hora
        return skipped;
    }

    /// <summary>Cria um plano novo a partir do Equilibrado, com o nome dado.</summary>
    public static Guid? Create(string name) =>
        Elevation.Windows is { } agent ? agent.PowerCreate(name) : CreateHere(name);

    public static Guid? CreateHere(string name)
    {
        Guid source = Balanced;
        IntPtr ptr = IntPtr.Zero;      // a API aloca o GUID novo (liberado com LocalFree)
        if (PowerDuplicateScheme(IntPtr.Zero, ref source, ref ptr) != 0 || ptr == IntPtr.Zero) return null;
        Guid g;
        try { g = Marshal.PtrToStructure<Guid>(ptr); }
        finally { LocalFree(ptr); }
        byte[] bytes = System.Text.Encoding.Unicode.GetBytes(name + "\0");
        PowerWriteFriendlyName(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero, bytes, (uint)bytes.Length);
        return g;
    }

    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
    [DllImport("powrprof.dll")]
    private static extern uint PowerEnumerate(IntPtr root, IntPtr scheme, IntPtr sub, uint access, uint index, byte[] buffer, ref uint size);
    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerDuplicateScheme(IntPtr root, ref Guid source, ref IntPtr dest);
    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteFriendlyName(IntPtr root, ref Guid scheme, IntPtr sub, IntPtr setting, byte[] buffer, uint size);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr mem);
}
