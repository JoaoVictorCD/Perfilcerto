using System.Text.Json.Nodes;
using PerfilCerto.Core.Agent;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>Em 28/12/2026 o aviso dizia alpha.93 (a anunciada antes) enquanto o agente instalava a alpha.94.</summary>
public class UpdateVersionTests
{
    [Fact]
    public void TheVersionIsTheOneTheAgentInstalled()
    {
        var (exe, version) = AgentClient.Installed(new JsonObject { ["exe"] = @"C:\p.exe", ["versao"] = "1.0.0-alpha.94" });
        Assert.Equal(@"C:\p.exe", exe);
        Assert.Equal("1.0.0-alpha.94", version);
    }

    [Fact]
    public void AMissingVersionIsNotInvented() =>
        Assert.Null(AgentClient.Installed(new JsonObject { ["exe"] = @"C:\p.exe" }).Version);

    [Fact]
    public void WithoutTheProgramItIsAnError() =>
        Assert.Throws<AgentException>(() => AgentClient.Installed(new JsonObject { ["versao"] = "1.0.0-alpha.94" }));
}
