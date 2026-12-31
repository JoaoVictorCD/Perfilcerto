using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace PerfilCerto.Hardware;

/// <summary>
/// Há um monitor externo em uso? Contar telas não responde: em "Duplicar" e em "Somente segunda tela" o Windows
/// conta uma só.
/// </summary>
public static class ExternalScreen
{
    private const uint OnlyActivePaths = 2;           // QDC_ONLY_ACTIVE_PATHS (wingdi.h)
    private const int BufferTooSmall = 122;           // ERROR_INSUFFICIENT_BUFFER: as telas mudaram entre as duas chamadas
    private const int MaxTries = 3;

    // DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY (wingdi.h): a tela do próprio notebook e a que só existe no programa
    private const uint Lvds = 6, DisplayPortEmbedded = 11, UdiEmbedded = 13, IndirectVirtual = 17, Internal = 0x80000000;

    /// <summary>false também se o Windows não responder.</summary>
    public static bool InUse() => AnyExternal(ActiveOutputs());

    public static bool AnyExternal(IEnumerable<uint> outputs) =>
        outputs.Any(o => o is not (Lvds or DisplayPortEmbedded or UdiEmbedded or IndirectVirtual or Internal));

    private static IEnumerable<uint> ActiveOutputs()
    {
        int error = 0;
        for (int i = 0; i < MaxTries; i++)
        {
            error = GetDisplayConfigBufferSizes(OnlyActivePaths, out uint paths, out uint modes);
            if (error != 0) break;
            var path = new PathInfo[paths];
            error = QueryDisplayConfig(OnlyActivePaths, ref paths, path, ref modes, new ModeInfo[modes], IntPtr.Zero);
            if (error == 0) return path.Take((int)paths).Select(p => p.OutputTechnology);
            if (error != BufferTooSmall) break;
        }
        Core.Log.Info($"O Windows não disse quais telas estão em uso (código {error})");
        return [];
    }

    [StructLayout(LayoutKind.Explicit, Size = 72)]
    private struct PathInfo                           // DISPLAYCONFIG_PATH_INFO: só o tipo de saída interessa
    {
        [FieldOffset(36)] public uint OutputTechnology;
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct ModeInfo;                          // DISPLAYCONFIG_MODE_INFO: exigido pela chamada, não é lido

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint paths, [Out] PathInfo[] path,
        ref uint modes, [Out] ModeInfo[] mode, IntPtr topology);
}
