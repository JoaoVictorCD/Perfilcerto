using System.Collections.Generic;
using PerfilCerto.Core;
using Xunit;

namespace PerfilCerto.Tests;

public class DiagnosticsTests
{
    private static Check C(string nome, string estado, bool naoTestado = false) =>
        new() { Grupo = "g", Nome = nome, Estado = estado, NaoTestado = naoTestado };

    [Fact]
    public void WorkIsDeterministic()
    {
        Assert.Equal(CpuLoad.Work(3, 10_000), CpuLoad.Work(3, 10_000));
        Assert.NotEqual(CpuLoad.Work(3, 10_000), CpuLoad.Work(4, 10_000));
    }

    [Fact]
    public void UntestedChecksKeepThePreviousCapability()
    {
        var checks = new List<Check>
        {
            C("Administrador", Check.Ok), C("Driver NVIDIA (NVML)", Check.NA, true), C("Ajuste de offset", Check.NA, true),
            C("Limite de clock", Check.NA, true), C("Teste curto (CUDA)", Check.NA, true), C("Planos de energia", Check.Aviso),
            C("Bandeja", Check.Ok), C("Modos da ASUS", Check.Falha),
        };
        var previous = new System.Text.Json.Nodes.JsonObject { ["otimizacao_gpu"] = true, ["limite_clock_gpu"] = false };
        var caps = Diagnostics.ComputeCapabilities(checks, previous);
        Assert.True(caps["otimizacao_gpu"]);        // do diagnóstico anterior
        Assert.False(caps["limite_clock_gpu"]);     // do diagnóstico anterior
        Assert.True(caps["monitor_gpu"]);           // não testado e sem anterior: tudo é tentado
        Assert.True(caps["perfis_cpu"]);            // aviso ainda libera
        Assert.False(caps["asus_modos"]);
        Assert.True(caps["bandeja"]);
        Assert.False(caps["consumo_cpu"]);          // verificação ausente = não liberado
    }

    [Fact]
    public void TextMatchesThePythonFormat()
    {
        var r = new DiagnosticReport("x", "1.0.0", "2026-12-13T22:30:00", "avisos", "1 ok, 1 avisos, 0 falhas, 0 não se aplicam.",
            new List<Check> { C("Windows", Check.Ok), C("Admin", Check.Aviso) }, new Dictionary<string, bool> { ["bandeja"] = true });
        string t = Diagnostics.Text(r);
        Assert.Contains("  [   OK] Windows: ", t);
        Assert.Contains("  [AVISO] Admin: ", t);
        Assert.Contains("  sim  bandeja", t);
    }
}
