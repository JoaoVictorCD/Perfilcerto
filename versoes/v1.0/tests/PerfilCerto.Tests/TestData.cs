using System;
using System.IO;
using System.Runtime.CompilerServices;

namespace PerfilCerto.Tests;

/// <summary>Os testes gravam numa pasta própria: antes, os erros de mentira deles iam para o perfilcerto.log de quem usa o programa.</summary>
internal static class TestData
{
    [ModuleInitializer]
    internal static void Isolate() =>
        Environment.SetEnvironmentVariable("PERFILCERTO_DATA", Path.Combine(Path.GetTempPath(), "PerfilCerto-testes"));
}
