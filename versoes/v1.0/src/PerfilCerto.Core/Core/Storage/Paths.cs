using System;
using System.IO;

namespace PerfilCerto.Core;

/// <summary>Onde o PerfilCerto guarda os dados. É a mesma pasta da versão em
/// Python (%LOCALAPPDATA%\PerfilCerto): perfis, otimização e relatórios
/// continuam valendo ao trocar de versão.</summary>
public static class Paths
{
    public static string DataDir
    {
        get
        {
            string? env = Environment.GetEnvironmentVariable("PERFILCERTO_DATA");
            string dir = !string.IsNullOrEmpty(env)
                ? env
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PerfilCerto");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string ConfigFile => Path.Combine(DataDir, "config.json");
    public static string CapabilitiesFile => Path.Combine(DataDir, "capacidades.json");
    /// <summary>O agente escreve no próprio arquivo (agente.log): dois processos no mesmo arquivo se atrapalhariam.</summary>
    public static string LogName { get; set; } = "perfilcerto.log";
    public static string LogFile => Path.Combine(DataDir, LogName);
}
