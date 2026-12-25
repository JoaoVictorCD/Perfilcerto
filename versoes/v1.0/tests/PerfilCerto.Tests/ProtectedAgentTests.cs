using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using PerfilCerto.Core;
using PerfilCerto.Hardware;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>O .exe que o agente abre como administrador: permissão, download e DLLs do WPF.</summary>
public sealed class ProtectedAgentTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("perfilcerto-teste").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void FileMovedFromTempGoesBackToTheFolderPermission()
    {
        string path = Path.Combine(_dir, "programa.exe");
        File.WriteAllText(path, "x");
        var file = new FileInfo(path);
        var own = new FileSecurity();
        own.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        own.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.FullControl, AccessControlType.Allow));
        own.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null), FileSystemRights.Modify, AccessControlType.Allow));
        file.SetAccessControl(own);

        Assert.True(ProtectedFile.InheritFromFolder(path));

        var now = new FileInfo(path).GetAccessControl();
        Assert.False(now.AreAccessRulesProtected);
        Assert.Empty(now.GetAccessRules(true, false, typeof(SecurityIdentifier)));
        Assert.NotEmpty(now.GetAccessRules(false, true, typeof(SecurityIdentifier)));
        Assert.False(ProtectedFile.InheritFromFolder(path));      // já certo: não mexe de novo
    }

    [Fact]
    public async Task DownloadThatStopsHalfwayGivesUp()
    {
        using var to = new MemoryStream();
        var ex = await Assert.ThrowsAsync<IOException>(() =>
            Updater.CopyAsync(new StalledStream(100), to, _ => { }, TimeSpan.FromMilliseconds(100), CancellationToken.None));
        Assert.Contains("parou no meio", ex.Message);
        Assert.True(Updater.IsNetwork(ex));                       // é tentado de novo
        Assert.Equal(100, to.Length);
    }

    [Fact]
    public async Task DownloadCopiesEverythingAndReports()
    {
        byte[] data = Enumerable.Range(0, 200_000).Select(i => (byte)i).ToArray();
        using var to = new MemoryStream();
        var seen = new List<long>();
        await Updater.CopyAsync(new MemoryStream(data), to, seen.Add, TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.Equal(data, to.ToArray());
        Assert.Equal(200_000, seen[^1]);
    }

    [Fact]
    public void ChangedDllIsReplacedAndTheRightOneIsKept()
    {
        string path = Path.Combine(_dir, "nativa.dll");
        File.WriteAllText(path, "outra coisa");
        WpfNative.Write(path, new byte[] { 1, 2, 3 });
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(path));
        // Em uso (a barra e a janela carregam a mesma): igual, não é regravada
        using var inUse = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        WpfNative.Write(path, new byte[] { 1, 2, 3 });
        Assert.Single(Directory.GetFiles(_dir));
    }

    /// <summary>Entrega alguns bytes e depois nunca mais responde.</summary>
    private sealed class StalledStream(int available) : MemoryStream(new byte[available])
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int n = Read(buffer.Span);
            if (n == 0) await Task.Delay(Timeout.Infinite, cancellationToken);
            return n;
        }
    }
}
