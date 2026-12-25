using System;
using System.Diagnostics;
using System.IO;

namespace PerfilCerto.Hardware;

/// <summary>Roda uma ferramenta do Windows (schtasks, wevtutil, powercfg) sem janela e devolve a saída.</summary>
public static class ProcessRunner
{
    /// <returns>Código de saída (-1 se passou do tempo) e o texto da saída padrão e de erro.</returns>
    public static (int Code, string Output) Run(string exe, string args, int timeoutMs = 15000)
    {
        // Pelo caminho completo: só com o nome, o Windows procuraria antes na pasta atual
        string inSystem = Path.Combine(Environment.SystemDirectory, exe + ".exe");
        var psi = new ProcessStartInfo(File.Exists(inSystem) ? inSystem : exe, args)
        {
            CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"Não foi possível abrir {exe}.");
        var error = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEndAsync();     // sem esperar aqui: senão o tempo máximo não valeria
        if (!p.WaitForExit(timeoutMs))
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            return (-1, output.Result);
        }
        return (p.ExitCode, output.Result + error.Result);
    }
}
