using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

namespace PerfilCerto.Core;

/// <summary>
/// As 5 DLLs nativas do WPF, carregadas antes da primeira janela. O jeito padrão do .NET é extraí-las em
/// %TEMP%\.net, e aí o programa inteiro passa a procurar DLLs primeiro naquela pasta, que qualquer programa
/// do usuário altera: o agente, com administrador, carregaria o que estivesse lá (visto em teste em
/// 24/12/2026). Por isso elas vão dentro do .exe como recurso (PerfilCerto.csproj). O agente não usa WPF
/// e não passa por aqui. Com a DLL já carregada, o Windows a entrega ao WPF pelo nome.
/// </summary>
public static class WpfNative
{
    private const string Prefix = "nativo/";
    private const int Attempts = 8;          // com a espera crescente, uns 6 s

    // A ordem importa: as de baixo usam as de cima
    private static readonly string[] Names =
    {
        "vcruntime140_cor3.dll", "D3DCompiler_47_cor3.dll", "wpfgfx_cor3.dll", "PresentationNative_cor3.dll", "PenImc_cor3.dll",
    };

    /// <summary>Fora do .exe publicado (compilação comum) não há recurso, e o .NET acha as DLLs sozinho.</summary>
    public static void Load(Assembly program, string folder)
    {
        if (program.GetManifestResourceInfo(Prefix + Names[0]) is null) return;
        Directory.CreateDirectory(folder);
        foreach (string name in Names)
        {
            using var resource = program.GetManifestResourceStream(Prefix + name)
                                 ?? throw new FileNotFoundException($"O programa está incompleto: falta {name}.");
            var content = new byte[resource.Length];
            resource.ReadExactly(content);
            string path = Path.Combine(folder, name);
            Write(path, content);
            NativeLibrary.Load(path);
        }
    }

    /// <summary>A pasta das DLLs: a versão do .NET no nome, porque a barra da versão antiga pode estar com as dela
    /// abertas. Com administrador, ao lado do .exe (em Arquivos de Programas só administrador grava).</summary>
    public static string Folder(bool admin) => Path.Combine(
        admin && Path.GetDirectoryName(Environment.ProcessPath) is string beside ? beside : Paths.DataDir,
        "nativo", Environment.Version.ToString());

    /// <summary>Grava só se faltar ou estiver diferente. A janela e a barra podem abrir juntas: cada uma usa o próprio temporário.</summary>
    public static void Write(string path, byte[] content)
    {
        for (int attempt = 1; !Same(path, content); attempt++)
        {
            string temp = $"{path}.{Environment.ProcessId}.tmp";
            try
            {
                File.WriteAllBytes(temp, content);
                File.Move(temp, path, overwrite: true);
            }
            catch (Exception ex) when (attempt < Attempts && ex is (IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(200 * attempt);        // o antivírus ou a outra cópia do programa está com o arquivo
            }
            finally
            {
                // Só existe se a troca não aconteceu; preso pelo antivírus, a próxima tentativa o regrava
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static bool Same(string path, byte[] content)
    {
        try { return File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(content); }
        catch (IOException) { return false; }       // ainda sendo gravado: tenta de novo
    }
}
