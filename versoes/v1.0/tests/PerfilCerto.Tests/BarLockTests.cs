using System;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using PerfilCerto.Core;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>Saber se a barra está aberta pela trava dela, sem erro mesmo quando o Windows nega o acesso.</summary>
public class BarLockTests
{
    private readonly string _name = $@"Local\PerfilCertoTeste_{Guid.NewGuid():N}";

    [Fact]
    public void AMissingLockMeansClosed() => Assert.False(MacShellHost.MutexExists(_name));

    [Fact]
    public void AnOpenLockMeansRunning()
    {
        using var held = new Mutex(false, _name);
        Assert.True(MacShellHost.MutexExists(_name));
    }

    /// <summary>Antes, este erro escapava no começo da atualização e deixava os botões bloqueados.</summary>
    [Fact]
    public void ALockWithDeniedAccessAlsoMeansRunning()
    {
        var security = new MutexSecurity();
        security.AddAccessRule(new MutexAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                                                   MutexRights.FullControl, AccessControlType.Deny));
        using var held = MutexAcl.Create(false, _name, out _, security);
        Assert.Throws<UnauthorizedAccessException>(() => Mutex.TryOpenExisting(_name, out _));    // o Windows nega mesmo
        Assert.True(MacShellHost.MutexExists(_name));
    }
}
