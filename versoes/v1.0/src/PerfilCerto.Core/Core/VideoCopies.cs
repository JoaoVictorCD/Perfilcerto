using System;
using System.IO;
using System.Linq;
using Microsoft.VisualBasic.FileIO;

namespace PerfilCerto.Core;

/// <summary>As cópias de vídeo que o papel de parede animado guarda na pasta do MacShell. Os originais não são daqui.</summary>
public static class VideoCopies
{
    public static string DefaultFolder => Path.Combine(MacShellHost.DataFolder, "papeis-animados");

    /// <summary>Só os vídeos diretamente na pasta; qualquer outra coisa ali não é cópia do PerfilCerto.</summary>
    public static FileInfo[] List(string? folder = null)
    {
        var dir = new DirectoryInfo(folder ?? DefaultFolder);
        return !dir.Exists ? Array.Empty<FileInfo>()
            : dir.GetFiles().Where(f => MacShellSettings.VideoExtensions.Contains(f.Extension.ToLowerInvariant())).ToArray();
    }

    /// <summary>Manda para a Lixeira do Windows. Devolve quantas não foram.</summary>
    public static int Recycle(string? folder = null)
    {
        int left = 0;
        foreach (var f in List(folder))
            try { FileSystem.DeleteFile(f.FullName, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                left++;
                Log.Error($"A cópia do vídeo {f.Name} não foi para a Lixeira", ex);
            }
        return left;
    }
}
