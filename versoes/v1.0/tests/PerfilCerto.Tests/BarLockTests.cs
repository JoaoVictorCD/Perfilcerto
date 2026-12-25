using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using PerfilCerto.Core;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>A barra do Mac: o aviso de quando ela não abre, e saber se ela está aberta pela trava dela, sem erro mesmo quando o Windows nega o acesso.</summary>
public class BarLockTests
{
    private readonly string _name = $@"Local\PerfilCertoTeste_{Guid.NewGuid():N}";

    /// <summary>O erro verdadeiro de abrir um programa que não existe, com a frase em inglês do .NET.</summary>
    [Fact]
    public void AProgramThatDoesNotOpenIsExplainedInTheLanguageOfWindows()
    {
        string missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".exe");
        var ex = Assert.Throws<Win32Exception>(() => Process.Start(new ProcessStartInfo(missing) { UseShellExecute = false }));
        Assert.Contains(missing, ex.Message);
        Assert.Equal($"{new Win32Exception(2).Message.TrimEnd('.')} (código 2)", Files.Reason(ex));
    }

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
