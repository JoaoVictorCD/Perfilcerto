using System;
using System.Collections.Generic;
using System.Threading;
using PerfilCerto.Core;
using PerfilCerto.Core.Agent;
using PerfilCerto.Hardware;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>O agente roda com administrador: só a lista fechada passa, com os limites do programa.</summary>
public class AgentPolicyTests
{
    [Fact]
    public void ReadsTheSensorsTheProgramUses()
    {
        Assert.Null(AgentPolicy.CheckAcpi(AsusAcpi.BuildCall(AsusAcpi.Dsts, AsusAcpi.TempCpu)));
        Assert.Null(AgentPolicy.CheckAcpi(AsusAcpi.BuildCall(AsusAcpi.Dsts, AsusAcpi.FanCurveGpu, 2)));
        Assert.Null(AgentPolicy.CheckAcpi(AsusAcpi.BuildCall(AsusAcpi.Dsts, Battery.ChargeLimitDevice)));
        Assert.NotNull(AgentPolicy.CheckAcpi(AsusAcpi.BuildCall(AsusAcpi.Dsts, 0x00120099)));     // fora da lista
        Assert.NotNull(AgentPolicy.CheckAcpi(AsusAcpi.BuildCall(AsusAcpi.Dsts, AsusAcpi.TempCpu, 5)));
        Assert.NotNull(AgentPolicy.CheckAcpi(new byte[12]));
    }

    [Fact]
    public void WritesOnlyModesEcoChargeLimitAndValidCurves()
    {
        Assert.Null(AgentPolicy.CheckAcpi(AsusAcpi.BuildCall(AsusAcpi.Devs, AsusAcpi.PerformanceMode, 2)));
        Assert.NotNull(AgentPolicy.CheckAcpi(AsusAcpi.BuildCall(AsusAcpi.Devs, AsusAcpi.PerformanceMode, 3)));
        Assert.Null(AgentPolicy.CheckAcpi(AsusAcpi.BuildCall(AsusAcpi.Devs, AsusAcpi.GpuEco, 1)));
        Assert.Null(AgentPolicy.CheckAcpi(AsusAcpi.BuildCall(AsusAcpi.Devs, Battery.ChargeLimitDevice, 80)));
        Assert.NotNull(AgentPolicy.CheckAcpi(AsusAcpi.BuildCall(AsusAcpi.Devs, Battery.ChargeLimitDevice, 5)));
        Assert.NotNull(AgentPolicy.CheckAcpi(AsusAcpi.BuildCall(AsusAcpi.Devs, AsusAcpi.TempCpu, 1)));   // sensor não se grava
        Assert.NotNull(AgentPolicy.CheckAcpi(AsusAcpi.BuildCall(AsusAcpi.Devs, AsusAcpi.GpuMux, 0)));    // MUX nunca

        var curve = AsusAcpi.EncodeFanCurve(Fans.BalancedGpu());
        Assert.Null(AgentPolicy.CheckAcpi(AsusAcpi.BuildCallBytes(AsusAcpi.Devs, AsusAcpi.FanCurveGpu, curve)));
        var broken = (byte[])curve.Clone();
        broken[9] = 150;                                              // 150% de rotação
        Assert.NotNull(AgentPolicy.CheckAcpi(AsusAcpi.BuildCallBytes(AsusAcpi.Devs, AsusAcpi.FanCurveGpu, broken)));
    }

    [Fact]
    public void ClockAndPowerLimitsMatchTheProgram()
    {
        Assert.Null(AgentPolicy.CheckOffset(Nvml.ClockGraphics, Limits.CoreOffsetCapMhz));
        Assert.NotNull(AgentPolicy.CheckOffset(Nvml.ClockGraphics, Limits.CoreOffsetCapMhz + 15));
        Assert.NotNull(AgentPolicy.CheckOffset(Nvml.ClockGraphics, -15));
        Assert.Null(AgentPolicy.CheckOffset(Nvml.ClockMem, Limits.MemOffsetCapMhz));
        Assert.NotNull(AgentPolicy.CheckOffset(1, 0));
        Assert.Null(AgentPolicy.CheckLock(1533));
        Assert.NotNull(AgentPolicy.CheckLock(50));
        Assert.Null(AgentPolicy.CheckPowerWrite(PowerPlans.Epp, 80));
        Assert.NotNull(AgentPolicy.CheckPowerWrite(PowerPlans.Epp, 101));
        Assert.NotNull(AgentPolicy.CheckPowerWrite(Guid.NewGuid(), 1));
        Assert.Null(AgentPolicy.CheckPlanName("PerfilCerto - Economia"));
        Assert.NotNull(AgentPolicy.CheckPlanName("Outro plano"));
    }

    [Fact]
    public void AsusServicesOnlyTheSafeListAndOnlyBackToAutoOrManual()
    {
        Assert.Null(AgentPolicy.CheckAsusRestore(new Dictionary<string, int> { ["ASUSSystemAnalysis"] = 2, ["ASUSLinkNear"] = 3 }));
        Assert.NotNull(AgentPolicy.CheckAsusRestore(new Dictionary<string, int> { ["ASUSOptimization"] = 2 }));   // teclas Fn: nunca
        Assert.NotNull(AgentPolicy.CheckAsusRestore(new Dictionary<string, int> { ["ASUSSystemAnalysis"] = 0 })); // "boot": não
        Assert.NotNull(AgentPolicy.CheckAsusRestore(new Dictionary<string, int> { ["WinDefend"] = 2 }));
        Assert.False(AsusServices.IsSafe("ASUSOptimization"));
        Assert.False(AsusServices.IsSafe("AsusAppService"));
        Assert.False(AsusServices.IsSafe("ArmouryCrateControlInterface"));
        Assert.True(AsusServices.IsSafe("asussystemdiagnosis"));
    }
}

/// <summary>Janela e agente conversando de verdade por um pipe (no CI, no mesmo processo).</summary>
public class AgentPipeTests
{
    [Fact]
    public void ClientTalksToServerAndRulesHoldOverThePipe()
    {
        string exe = Environment.ProcessPath!;
        var server = new AgentServer("teste", exe);
        var thread = new Thread(server.Run) { IsBackground = true };
        thread.Start();
        using var client = AgentClient.WaitFor(TimeSpan.FromSeconds(10));
        Assert.NotNull(client);
        Assert.Equal("teste", client!.Version);
        var refused = Assert.Throws<AgentException>(() => client.SetOffset(Nvml.ClockGraphics, 5000));
        Assert.Contains("limite", refused.Message);
        Assert.Throws<AgentException>(() => client.PowerCreate("Outro plano"));
        Assert.Throws<AgentException>(() => client.Call(AsusAcpi.BuildCall(AsusAcpi.Devs, AsusAcpi.GpuMux, 0)));
        if (!TestedModel.WritesAllowed) Assert.Throws<AgentException>(() => client.CreateRestorePoint());   // fora do modelo testado, nada
        client.Quit();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)));
    }
}
