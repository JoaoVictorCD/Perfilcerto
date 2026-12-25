using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.ServiceProcess;
using PerfilCerto.Hardware;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>Desativar um serviço de verdade, e não só no registro.</summary>
public class ServiceControlTests
{
    [Theory]
    [InlineData(true, AsusServices.Automatic, true)]
    [InlineData(false, AsusServices.Manual, true)]
    [InlineData(true, AsusServices.Disabled, true)]        // desativado, mas rodando: ainda falta parar
    [InlineData(false, AsusServices.Disabled, false)]
    public void ARunningServiceIsStillActiveEvenIfDisabled(bool running, int start, bool active) =>
        Assert.Equal(active, new AsusServices.State(AsusServices.Safe[0], running, start).Active);

    [Fact]
    public void OneRefusalDoesNotStopTheOthersAndAllReasonsAppear()
    {
        var done = new List<string>();
        var ex = Assert.Throws<InvalidOperationException>(() => AsusServices.ForAll(new[] { "a", "b", "c", "d" }, name =>
        {
            if (name is "a" or "c") throw new InvalidOperationException("recusou " + name);
            done.Add(name);
        }));
        Assert.Equal(new[] { "b", "d" }, done);
        Assert.Equal("recusou a; recusou c", ex.Message);
    }

    [Fact]
    public void AServiceThatDoesNotExistIsRefusedWithTheReason()
    {
        string name = "PerfilCertoNaoExiste" + Guid.NewGuid().ToString("N");
        var ex = Assert.Throws<InvalidOperationException>(() => ServiceControl.SetStartType(name, AsusServices.Disabled));
        Assert.Contains(name, ex.Message);
        Assert.Contains("1060", ex.Message);               // ERROR_SERVICE_DOES_NOT_EXIST
    }

    /// <summary>Precisa de administrador, então só confere de verdade no GitHub. O serviço é inventado e aponta para um
    /// programa que não existe: ativado, abrir dá "arquivo não encontrado"; desativado, o Windows nem tenta.</summary>
    [Fact]
    public void TheServiceManagerRefusesToStartADisabledService()
    {
        if (!Elevation.IsAdmin) return;
        string name = "PerfilCertoTeste" + Guid.NewGuid().ToString("N");
        Assert.Equal(0, Sc("create", name, "binPath=", @"C:\PerfilCerto-nao-existe.exe", "start=", "demand"));
        try
        {
            Assert.Equal(2, StartError(name));             // ERROR_FILE_NOT_FOUND
            ServiceControl.SetStartType(name, AsusServices.Disabled);
            Assert.Equal(1058, StartError(name));          // ERROR_SERVICE_DISABLED
            ServiceControl.SetStartType(name, AsusServices.Manual);
            Assert.Equal(2, StartError(name));
        }
        finally { Sc("delete", name); }
    }

    private static int StartError(string name)
    {
        using var service = new ServiceController(name);
        var ex = Assert.Throws<InvalidOperationException>(() => service.Start());
        return Assert.IsType<Win32Exception>(ex.InnerException).NativeErrorCode;
    }

    private static int Sc(params string[] args)
    {
        using var p = Process.Start(new ProcessStartInfo("sc.exe", args) { UseShellExecute = false, CreateNoWindow = true })!;
        Assert.True(p.WaitForExit(15000));
        return p.ExitCode;
    }
}
