using System;
using System.Collections.Generic;
using PerfilCerto.Core.Agent;
using PerfilCerto.Hardware;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>O ponto de restauração antes dos drivers. Em 25/12/2026 a janela, sem administrador, tentava criar
/// ela mesma e o Windows respondia "Acesso negado".</summary>
public class RestorePointTests
{
    private static readonly DateTime Now = new(2026, 12, 25, 10, 0, 0);

    [Fact]
    public void WithoutAdminTheAgentCreatesIt()
    {
        var agent = new FakeAgent(() => new RestorePointResult(true, "criado pelo agente"));
        Assert.Equal(new RestorePointResult(true, "criado pelo agente"), RestorePoint.Create(agent));
        Assert.Equal(1, agent.Calls);
    }

    [Fact]
    public void AnAgentThatFailsBecomesAMessageInsteadOfAnError()
    {
        foreach (var error in new Exception[] { new AgentException("não respondeu"), new System.IO.IOException("não respondeu") })
        {
            var agent = new FakeAgent(() => throw error);
            var result = RestorePoint.Create(agent);
            Assert.False(result.Ok);
            Assert.Contains("não respondeu", result.Message);
            Assert.Equal(1, agent.Calls);
        }
    }

    [Fact]
    public void TakingTooLongSaysTheWindowsMayStillBeWorking()
    {
        var result = RestorePoint.Create(new FakeAgent(() => throw new OperationCanceledException("The operation was canceled.")));
        Assert.False(result.Ok);
        Assert.Contains("ainda pode estar criando", result.Message);
        Assert.DoesNotContain("canceled", result.Message);
    }

    [Fact]
    public void ReadsTheWindowsTimeAndNeverTakesABadOneAsRecent()
    {
        var utc = new DateTime(2026, 12, 25, 13, 0, 0, DateTimeKind.Utc);
        Assert.Equal(utc.ToLocalTime(), RestorePoint.ParseTime("20261225130000.000000-000"));
        Assert.Equal(DateTime.MinValue, RestorePoint.ParseTime(null));
        Assert.Equal(DateTime.MinValue, RestorePoint.ParseTime("ontem"));
    }

    [Fact]
    public void ANewPointInTheListIsSuccess()
    {
        var after = new RestorePointInfo(8, Now);
        Assert.True(RestorePoint.Judge(0, null, after, Now).Ok);
        Assert.True(RestorePoint.Judge(0, new(7, Now.AddDays(-3)), after, Now).Ok);
    }

    [Fact]
    public void CodeZeroWithoutANewPointOnlyCountsIfTheLastOneIsRecent()
    {
        var recent = new RestorePointInfo(7, Now.AddHours(-5));
        var result = RestorePoint.Judge(0, recent, recent, Now);
        Assert.True(result.Ok);
        Assert.Contains("25/12 às 05:00", result.Message);

        var old = new RestorePointInfo(7, Now.AddDays(-3));
        Assert.False(RestorePoint.Judge(0, old, old, Now).Ok);
        Assert.False(RestorePoint.Judge(0, null, null, Now).Ok);
    }

    [Fact]
    public void AnErrorCodeIsNeverSuccess()
    {
        var result = RestorePoint.Judge(1058, null, new(8, Now), Now);
        Assert.False(result.Ok);
        Assert.Contains("1058", result.Message);
    }

    private sealed class FakeAgent(Func<RestorePointResult> create) : ISystemWriter
    {
        public int Calls { get; private set; }

        public RestorePointResult CreateRestorePoint()
        {
            Calls++;
            return create();
        }

        public bool PowerActivate(Guid scheme) => throw new NotSupportedException();
        public bool PowerWrite(Guid scheme, Guid setting, int value) => throw new NotSupportedException();
        public Guid? PowerCreate(string name) => throw new NotSupportedException();
        public RescanResult RescanDevices() => throw new NotSupportedException();
        public GpuRestart RestartGpu() => throw new NotSupportedException();
        public void NvServicesStop() => throw new NotSupportedException();
        public void NvServicesRestart() => throw new NotSupportedException();
        public Dictionary<string, int> AsusServicesDisable() => throw new NotSupportedException();
        public void AsusServicesRestore(IReadOnlyDictionary<string, int> before) => throw new NotSupportedException();
        public void MachineValue(string subKey, string name, int? value) => throw new NotSupportedException();
    }
}
