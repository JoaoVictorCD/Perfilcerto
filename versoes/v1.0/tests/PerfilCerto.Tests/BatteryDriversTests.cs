using System.Collections.Generic;
using PerfilCerto.Core;
using Xunit;

namespace PerfilCerto.Tests;

public sealed class BatteryDriversTests
{
    [Theory]
    [InlineData(40, 60)]
    [InlineData(60, 60)]
    [InlineData(75, 80)]
    [InlineData(80, 80)]
    [InlineData(95, 100)]
    [InlineData(100, 100)]
    public void ChargeLimitOnlyManufacturerValues(int asked, int applied) => Assert.Equal(applied, Battery.Normalize(asked));

    [Fact]
    public void BiosAndModelFromBiosVersion()
    {
        Assert.Equal(("FX608JHR", "312"), DriverUpdates.BiosAndModel("FX608JHR.312"));
        Assert.Equal(("X", ""), DriverUpdates.BiosAndModel("X"));
    }

    private const string Json = """
    {"Result":{"Obj":[
      {"Name":"Graphics","Files":[
        {"Title":"NVIDIA Graphics Driver","Version":"V32.0.15.6211","ReleaseDate":"2026/11/02",
         "DownloadUrl":{"Global":"https://dlcdnets.asus.com/pub/ASUS/nb/Drivers/VGA/nv.zip"},
         "HardwareInfoList":[{"hardwareid":"PCI\\VEN_10DE&DEV_2D59&REV_A1"}]},
        {"Title":"NVIDIA Graphics Driver","Version":"V32.0.15.5000","ReleaseDate":"2026/06/01",
         "DownloadUrl":{"Global":"https://dlcdnets.asus.com/old.zip"},"HardwareInfoList":[]}]},
      {"Name":"Software","Files":[
        {"Title":"Armoury Crate & Aura Creator Installer","Version":"V6","ReleaseDate":"2026/01/01",
         "DownloadUrl":{"Global":"https://dlcdnets.asus.com/ac.zip"},"HardwareInfoList":[]}]}
    ]}}
    """;

    [Fact]
    public void ParsesAsusFeedKeepingNewestAndSkippingApps()
    {
        var items = DriverUpdates.Parse(Json, bios: false);
        var item = Assert.Single(items);
        Assert.Equal("32.0.15.6211", item.Version);
        Assert.Equal(new[] { @"PCI\VEN_10DE&DEV_2D59" }, item.HardwareIds);
        Assert.Equal("Graphics", item.Category);
        Assert.Empty(DriverUpdates.Parse("{\"Result\":\"\"}", false));
    }

    [Fact]
    public void ComparesWithInstalledDrivers()
    {
        var item = DriverUpdates.Parse(Json, false)[0];
        var inventory = new List<DriverUpdates.LocalDriver>
        {
            new(@"PCI\VEN_10DE&DEV_2D59&SUBSYS_1234", "32.0.15.6147", false, "RTX 5050"),
        };
        DriverUpdates.Resolve(item, "312", inventory);
        Assert.Equal("nova", item.Status);
        Assert.Equal("32.0.15.6147", item.Installed);

        inventory[0] = new(@"PCI\VEN_10DE&DEV_2D59&SUBSYS_1234", "32.0.15.6211", false, "RTX 5050");
        DriverUpdates.Resolve(item, "312", inventory);
        Assert.Equal("em-dia", item.Status);

        var bios = new DriverItem { Title = "BIOS 314", Version = "314", IsBios = true };
        DriverUpdates.Resolve(bios, "312", inventory);
        Assert.Equal("nova", bios.Status);
    }

    [Theory]
    [InlineData("https://dlcdnets.asus.com/pub/x.zip", true)]
    [InlineData("https://asus.com/x", true)]
    [InlineData("http://dlcdnets.asus.com/pub/x.zip", false)]
    [InlineData("https://asus.com.evil.example/x", false)]
    [InlineData("https://notasus.com/x", false)]
    public void OnlyOfficialAsusLinks(string url, bool ok) => Assert.Equal(ok, DriverUpdates.IsOfficialUrl(url));
}

public sealed class DriverInstallerTests : System.IDisposable
{
    private readonly string _dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pc-drv-" + System.Guid.NewGuid().ToString("N"));
    public DriverInstallerTests() => System.IO.Directory.CreateDirectory(_dir);
    public void Dispose() { try { System.IO.Directory.Delete(_dir, true); } catch (System.IO.IOException) { } }

    private static DriverItem D(string cat, string title, string status = "nova", bool bios = false) =>
        new() { Category = cat, Title = title, Version = "1.0", Status = status, IsBios = bios, Url = "https://dlcdnets.asus.com/x.zip" };

    [Fact]
    public void PlanSkipsBiosAndUpToDateAndOrdersChipsetFirst()
    {
        var plan = DriverInstaller.Plan(new[]
        {
            D("Software and Utility", "ASUS System Control Interface"),
            D("Audio", "Realtek Audio Driver"),
            D("BIOS", "BIOS 314", bios: true),
            D("Chipset", "Intel Chipset Driver"),
            D("Graphics", "NVIDIA Graphics Driver", "em-dia"),
            D("Networking", "Intel WiFi Driver"),
        });
        Assert.Equal(new[] { "Intel Chipset Driver", "Realtek Audio Driver", "Intel WiFi Driver", "ASUS System Control Interface" },
                     plan.ConvertAll(d => d.Title));
    }

    [Fact]
    public void ExtractRefusesZipSlip()
    {
        string zip = System.IO.Path.Combine(_dir, "mau.zip");
        using (var a = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            a.CreateEntry("../fora.txt");
        Assert.Throws<System.InvalidOperationException>(() => DriverInstaller.ExtractSafe(zip, System.IO.Path.Combine(_dir, "x")));
    }

    [Fact]
    public void FindsAsusSetupInsideSingleFolder()
    {
        string root = System.IO.Path.Combine(_dir, "pacote");
        string inner = System.IO.Path.Combine(root, "Audio_V6");
        System.IO.Directory.CreateDirectory(inner);
        System.IO.File.WriteAllText(System.IO.Path.Combine(inner, "AsusSetup.exe"), "");
        System.IO.File.WriteAllText(System.IO.Path.Combine(inner, "outro.exe"), "");
        var (exe, _, kind) = DriverInstaller.FindInstaller(root, System.IO.Path.Combine(_dir, "a.zip"));
        Assert.EndsWith("AsusSetup.exe", exe);
        Assert.Equal("instalador", kind);
    }

    [Fact]
    public void InfOnlyPackageUsesPnputil()
    {
        string root = System.IO.Path.Combine(_dir, "pacote");
        System.IO.Directory.CreateDirectory(System.IO.Path.Combine(root, "a"));
        System.IO.Directory.CreateDirectory(System.IO.Path.Combine(root, "b"));
        System.IO.File.WriteAllText(System.IO.Path.Combine(root, "a", "driver.inf"), "");
        var (exe, args, kind) = DriverInstaller.FindInstaller(root, System.IO.Path.Combine(_dir, "a.zip"));
        Assert.Equal("pnputil.exe", exe);
        Assert.Equal("pnputil", kind);
        Assert.Contains("/subdirs /install", args);
    }
}

public sealed class Benchmark3DTests
{
    private static BenchResult R(string label, double fps, double? cpu, double? gpu, bool ok = true) =>
        new() { Label = label, Fps = fps, CpuW = cpu, GpuW = gpu, Ok = ok };

    [Fact]
    public void PicksFastestAndMostEfficient()
    {
        var list = new System.Collections.Generic.List<BenchResult>
        {
            R("Economia", 40, 12, null),          // placa integrada: só a CPU
            R("Equilibrado", 110, 20, 45),
            R("Desempenho", 130, 35, 80),
            R("Desempenho (fábrica)", 150, 40, 90, ok: false),
        };
        var (fastest, efficient) = Benchmark3D.Best(list);
        Assert.Equal("Desempenho", fastest!.Label);           // o que falhou não conta
        Assert.Equal("Economia", efficient!.Label);           // 40 / 12 = 3,33 FPS por W
        Assert.Equal(65, list[1].TotalW);
        Assert.Contains("Mais rápido: Desempenho", Benchmark3D.Summary(list));
        Assert.Contains("1 perfil(is) com problema", Benchmark3D.Summary(list));
    }
}
