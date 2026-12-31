using PerfilCerto.Hardware;
using Xunit;

namespace PerfilCerto.Tests;

public class StartupTests
{
    [Fact]
    public void AgentTaskRunsAsAdminOnDemandOnBattery()
    {
        string xml = Startup.AgentXml(@"C:\a&b\PerfilCerto-v1.exe", @"PC\usuario");
        Assert.StartsWith("<?xml", xml);
        Assert.Contains("<RunLevel>HighestAvailable</RunLevel>", xml);
        Assert.Contains("<Triggers />", xml);                     // só abre quando a janela pede
        Assert.DoesNotContain("LogonTrigger", xml);
        Assert.Contains("<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>", xml);
        Assert.Contains("<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>", xml);
        Assert.Contains("<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>", xml);
        Assert.Contains(@"<Command>C:\a&amp;b\PerfilCerto-v1.exe</Command>", xml);
        Assert.Contains("<Arguments>--agente</Arguments>", xml);
        System.Xml.Linq.XDocument.Parse(xml);   // XML válido
    }

    [Fact]
    public void RunEntryOpensTheWindowInTheTray()
    {
        string cmd = Startup.RunCommand(@"C:\Program Files\Perfilcerto\PerfilCerto-v1 (1).exe");
        Assert.Equal(@"""C:\Program Files\Perfilcerto\PerfilCerto-v1 (1).exe"" --bandeja", cmd);
        Assert.True(Startup.PointsTo(cmd, @"c:\program files\perfilcerto\perfilcerto-v1 (1).exe"));
        Assert.False(Startup.PointsTo(@"""C:\Python315\pythonw.exe"" run.py --bandeja", @"C:\Apps\PerfilCerto-v1.exe"));
    }
}
