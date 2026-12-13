using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace PerfilCerto.Hardware;

/// <summary>Programas que também trocam o modo da ASUS ou os ajustes da GPU.
/// Abertos junto com o PerfilCerto, os dois brigam: as trocas demoram e os
/// valores mudam sozinhos.</summary>
public static class Apps
{
    private static readonly Dictionary<string, string> Conflicting = new(StringComparer.OrdinalIgnoreCase)
    {
        ["GHelper"] = "G-Helper",
        ["ArmouryCrate"] = "Armoury Crate",
        ["ArmouryCrate.Service"] = "Armoury Crate",
        ["MSIAfterburner"] = "MSI Afterburner",
        ["EVGA Precision X1"] = "EVGA Precision X1",
        ["ThrottleStop"] = "ThrottleStop",
    };

    public static List<string> ConflictingRunning()
    {
        var found = new SortedSet<string>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
                if (Conflicting.TryGetValue(p.ProcessName, out var label)) found.Add(label);
        }
        return new List<string>(found);
    }

    public static string NameOf(uint pid)
    {
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName + ".exe";
        }
        catch (Exception) { return $"processo {pid}"; }
    }
}
