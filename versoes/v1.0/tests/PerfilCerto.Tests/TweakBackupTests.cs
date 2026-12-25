using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using PerfilCerto.Hardware;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>O backup.json dos ajustes do Windows, numa pasta própria do teste (nunca o arquivo de verdade).</summary>
public sealed class TweakBackupTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pc-backup-" + Guid.NewGuid().ToString("N"));
    private string Main => Path.Combine(_dir, "backup.json");
    private string Copy => Main + ".bak";

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (DirectoryNotFoundException) { } }

    private static Dictionary<string, WindowsTweaks.Saved> Values(params string[] names) =>
        names.ToDictionary(n => n, n => new WindowsTweaks.Saved(@"HKCU:\Teste", n, true, 1, RegistryValueKind.DWord));

    private string[] Broken() => Directory.GetFiles(_dir, "backup-estragado-*.json");

    [Fact]
    public void SavesTwoEqualFilesWithBom()
    {
        new TweakBackup(Main).Save(Values("A", "B"));
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, File.ReadAllBytes(Main).Take(3));       // o PowerShell 5.1 precisa dele
        Assert.Equal(File.ReadAllBytes(Main), File.ReadAllBytes(Copy));
        Assert.Equal(new[] { "A", "B" }, new TweakBackup(Main).Load().Keys);
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Theory]
    [InlineData("")]                                   // a energia caiu antes de o conteúdo chegar ao disco
    [InlineData("\0\0\0\0\0\0\0\0")]
    [InlineData("{ \"A\": { \"Caminho\": \"HK")]       // cortado no meio
    [InlineData("[]")]
    [InlineData("{ \"A\": { \"Existia\": \"talvez\" } }")]
    public void ABrokenFileIsReplacedByTheCopy(string content)
    {
        var backup = new TweakBackup(Main);
        backup.Save(Values("A", "B"));
        File.WriteAllText(Main, content);
        Assert.Equal(new[] { "A", "B" }, backup.Load().Keys);
        Assert.False(backup.Lost);

        backup.Save(Values("A", "B", "C"));
        Assert.Equal(new[] { "A", "B", "C" }, new TweakBackup(Main).Load().Keys);
        Assert.Equal(content, File.ReadAllText(Assert.Single(Broken())));                     // o ruim fica guardado
    }

    [Fact]
    public void WithoutAGoodCopyTheLossIsTold()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Main, "");
        var backup = new TweakBackup(Main);
        Assert.Empty(backup.Load());
        Assert.True(backup.Lost);
        backup.Save(Values("A"));
        Assert.False(backup.Lost);
        Assert.Single(Broken());
    }

    [Fact]
    public void AMissingFileIsNotALossAndDoesNotBringTheCopyBack()
    {
        var backup = new TweakBackup(Main);
        backup.Save(Values("A"));
        File.Move(Main, Path.Combine(_dir, "backup-restaurado.json"));                        // o que o DESFAZER.bat faz
        Assert.Empty(backup.Load());
        Assert.False(backup.Lost);
    }

    [Fact]
    public void ChangesMadeAtTheSameTimeAreAllKept()
    {
        var backup = new TweakBackup(Main);
        System.Threading.Tasks.Parallel.For(0, 20, i =>
            backup.Update(b => b.TryAdd("V" + i, new WindowsTweaks.Saved("", "V" + i, true, i, RegistryValueKind.DWord))));
        Assert.Equal(20, backup.Load().Count);
    }

    [Fact]
    public void TheImageToGoBackToIsNotDeleted() =>
        Assert.Equal(new[] { @"C:\x\1.jpg" },
                     Wallpaper.OldCopies(new[] { @"C:\x\1.jpg", @"C:\x\2.jpg", @"C:\x\3.jpg" }, @"C:\x\3.jpg", @"c:\X\2.JPG"));

    [Fact]
    public void GoingBackOnlySaysWhatWentBack()
    {
        Assert.Null(Wallpaper.DescribeRestore(null, true));
        Assert.Contains("não há cópia", Wallpaper.DescribeRestore(null, null));
        Assert.Contains("não voltou", Wallpaper.DescribeRestore(null, false));
        string refused = Wallpaper.DescribeRestore("O Windows não aceitou a imagem de antes.", true)!;
        Assert.StartsWith("O Windows não aceitou", refused);
        Assert.DoesNotContain("Papel de parede de antes de volta", refused);
        Assert.Contains("A tela de bloqueio de antes voltou", refused);
    }

    [Fact]
    public void ALockedFileIsNotABrokenOne()
    {
        var backup = new TweakBackup(Main);
        backup.Save(Values("A"));
        using (new FileStream(Main, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => backup.Load());
            Assert.ThrowsAny<IOException>(() => backup.Save(Values("B")));
        }
        Assert.Equal(new[] { "A" }, backup.Load().Keys);
        Assert.Empty(Broken());
    }
}
