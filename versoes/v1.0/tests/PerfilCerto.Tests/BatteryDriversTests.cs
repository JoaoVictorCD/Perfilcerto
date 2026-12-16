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
