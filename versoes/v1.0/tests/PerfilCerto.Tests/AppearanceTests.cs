using System;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using PerfilCerto.Core;
using PerfilCerto.Core.Agent;
using PerfilCerto.Hardware;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>Aba Personalização, aparência do Mac: config.txt do MacShell, backup.json e valores de máquina.</summary>
public class AppearanceTests
{
    // No formato que o Configurar.ps1 do MacShell grava (ConvertTo-Json do PowerShell)
    private const string InstallerBackup = """
        {
            "HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\StuckRects3|Settings":  {
                "Caminho":  "HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\StuckRects3",
                "Nome":  "Settings", "Existia":  true, "Valor":  [ 48, 0, 0, 0, 254, 255, 255, 255, 2, 0 ], "Tipo":  "Binary"
            },
            "HKLM:\\SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers|HwSchMode":  {
                "Caminho":  "HKLM:\\SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers", "Nome":  "HwSchMode",
                "Existia":  false, "Valor":  null, "Tipo":  "DWord"
            },
            "HKCU:\\Control Panel\\Desktop|MenuShowDelay":  {
                "Caminho":  "HKCU:\\Control Panel\\Desktop", "Nome":  "MenuShowDelay", "Existia":  true, "Valor":  "400", "Tipo":  "String"
            },
            "HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize|AppsUseLightTheme":  {
                "Caminho":  "HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize", "Nome":  "AppsUseLightTheme",
                "Existia":  true, "Valor":  1, "Tipo":  "DWord"
            }
        }
        """;

    [Fact]
    public void ReadsTheInstallerBackupAndWritesItBackTheSameWay()
    {
        var backup = WindowsTweaks.ParseBackup(InstallerBackup);
        var bar = WindowsTweaks.All.Single(t => t.Id == "barra-oculta").Values[0];
        Assert.Equal(new byte[] { 48, 0, 0, 0, 254, 255, 255, 255, 2, 0 }, backup[bar.BackupKey].Data);
        Assert.Equal(RegistryValueKind.Binary, backup[bar.BackupKey].Kind);
        var gpu = WindowsTweaks.All.Single(t => t.Id == "gpu-agendamento").Values[0];
        Assert.True(gpu.Machine);
        Assert.False(backup[gpu.BackupKey].Existed);
        var menu = WindowsTweaks.All.Single(t => t.Id == "menus-rapidos").Values[0];
        Assert.Equal("400", backup[menu.BackupKey].Data);
        var theme = WindowsTweaks.All.Single(t => t.Id == "tema-escuro").Values[0];
        Assert.Equal(1, backup[theme.BackupKey].Data);

        var again = WindowsTweaks.ParseBackup(WindowsTweaks.FormatBackup(backup));
        Assert.Equal(backup.Keys.OrderBy(k => k), again.Keys.OrderBy(k => k));
        foreach (var (k, v) in backup)
        {
            Assert.Equal(v.Existed, again[k].Existed);
            Assert.Equal(v.Kind, again[k].Kind);
            Assert.True(WindowsTweaks.Same(v.Data, again[k].Data), k);
        }
    }

    [Fact]
    public void EveryTweakMatchesTheInstallerKeys()
    {
        // Cada valor que o PerfilCerto mexe tem a mesma chave que o Configurar.ps1 usa no backup
        foreach (var v in WindowsTweaks.All.SelectMany(t => t.Values))
        {
            Assert.Matches(@"^HK(CU|LM):\\[^|]+\|[^|]+$", v.BackupKey);
            if (v.Machine)
                Assert.Null(AgentPolicy.CheckMachineValue(v.SubKey, v.Name, v.Data as int?));   // o agente aceita o que a lista pede
        }
    }

    [Fact]
    public void AgentOnlyWritesTheListedMachineValues()
    {
        Assert.Null(AgentPolicy.CheckMachineValue(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 2));
        Assert.Null(AgentPolicy.CheckMachineValue(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", null));
        Assert.NotNull(AgentPolicy.CheckMachineValue(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 7));
        Assert.NotNull(AgentPolicy.CheckMachineValue(@"SYSTEM\CurrentControlSet\Services\WinDefend", "Start", 4));
        Assert.NotNull(AgentPolicy.CheckMachineValue(@"SOFTWARE\Policies\Microsoft\Dsh", "Outra", 0));
        Assert.Null(AgentPolicy.CheckMachineValue(@"SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", 1));
    }

    [Fact]
    public void DriversLeaveWindowsUpdateButSecurityFixesNeverDo()
    {
        const string wu = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";
        var v = Assert.Single(WindowsTweaks.All.Single(t => t.Id == "sem-drivers-update").Values);
        Assert.Equal((wu, "ExcludeWUDriversInQualityUpdate", 1), (v.SubKey, v.Name, v.Data as int?));
        Assert.True(v.Machine);
        Assert.Null(AgentPolicy.CheckMachineValue(wu, v.Name, 0));           // desfazer: o 0 de antes
        Assert.Null(AgentPolicy.CheckMachineValue(wu, v.Name, null));        // desfazer: não existia
        Assert.NotNull(AgentPolicy.CheckMachineValue(wu, v.Name, 2));
        Assert.NotNull(AgentPolicy.CheckMachineValue(wu + @"\AU", "NoAutoUpdate", 1));
        Assert.NotNull(AgentPolicy.CheckMachineValue(wu, "NoAutoUpdate", 1));
        Assert.NotNull(AgentPolicy.CheckMachineValue(wu, "DisableWindowsUpdateAccess", 1));
        Assert.DoesNotContain(WindowsTweaks.All.SelectMany(t => t.Values), x => x.Name == "NoAutoUpdate");
    }

    [Fact]
    public void MacShellOptionsKeepCommentsAndAddWhatIsMissing()
    {
        string file = Path.Combine(Path.GetTempPath(), $"macshell-{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllText(file, "# Configuracoes do MacShell\r\n# tema: escuro ou claro\r\ntema=escuro\r\nanimacoes=s\r\n");
            Assert.Equal("sim", MacShellSettings.Read(file)["animacoes"]);
            Assert.Equal("48", MacShellSettings.Read(file)["tamanho_icone"]);          // padrão do MacShell
            MacShellSettings.Write("tema", "claro", file);
            MacShellSettings.Write("tamanho_icone", "56", file);
            var lines = File.ReadAllLines(file);
            Assert.Contains("# tema: escuro ou claro", lines);
            Assert.Contains("tema=claro", lines);
            Assert.DoesNotContain("tema=escuro", lines);
            Assert.Contains("tamanho_icone=56", lines);
            Assert.Equal("claro", MacShellSettings.Read(file)["tema"]);
            Assert.Throws<ArgumentException>(() => MacShellSettings.Write("tema", "rosa", file));
            Assert.Throws<ArgumentException>(() => MacShellSettings.Write("qualquer", "sim", file));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void VideoWallpaperIsReadAndTurnedOff()
    {
        string file = Path.Combine(Path.GetTempPath(), $"macshell-{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllText(file, "tema=escuro\r\npapel_animado=C:\\Users\\Eu\\Videos\\Lago da Lua.mp4\r\n");
            Assert.Equal(@"C:\Users\Eu\Videos\Lago da Lua.mp4", MacShellSettings.Video(file));   // caixa e espaços mantidos
            Assert.Null(MacShellSettings.SetVideo(null, file));
            Assert.Null(MacShellSettings.Video(file));
            Assert.Contains("papel_animado=", File.ReadAllLines(file));
            Assert.Equal("pausar", MacShellSettings.Read(file)["papel_animado_bateria"]);
            Assert.Throws<ArgumentException>(() => MacShellSettings.SetVideo(@"C:\video.avi", file));
        }
        finally { File.Delete(file); }
    }
}

