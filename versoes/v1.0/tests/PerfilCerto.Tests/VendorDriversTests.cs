using System.Collections.Generic;
using PerfilCerto.Core;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>Drivers das placas de vídeo direto da NVIDIA e da Intel (respostas reais, encurtadas).</summary>
public class VendorDriversTests
{
    private const string NvidiaXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <LookupValueSearch><LookupValues>
          <LookupValue ParentID="131"><Name>NVIDIA GeForce RTX 5050</Name><Value>1090</Value></LookupValue>
          <LookupValue ParentID="133"><Name>NVIDIA GeForce RTX 5050 Laptop GPU</Name><Value>1091</Value></LookupValue>
        </LookupValues></LookupValueSearch>
        """;

    private const string NvidiaJson = """
        {"Success":"1","IDS":[{"downloadInfo":{"Success":"1","Name":"GeForce%20Game%20Ready%20Driver",
         "Version":"621.47","ReleaseDateTime":"Tue Dec 01, 2026","IsBeta":"0","IsWHQL":"1",
         "DownloadURL":"https://us.download.nvidia.com/Windows/621.47/621.47-notebook-win10-win11-64bit-international-dch-whql.exe",
         "DownloadURLFileSize":"1.04 GB"}}]}
        """;

    [Fact]
    public void FindsTheLaptopGpuAndItsLatestDriver()
    {
        Assert.Equal((133, 1091), VendorDrivers.NvidiaProduct(NvidiaXml, "NVIDIA GeForce RTX 5050 Laptop GPU"));
        Assert.Null(VendorDrivers.NvidiaProduct(NvidiaXml, "NVIDIA GeForce RTX 4060 Laptop GPU"));
        var item = VendorDrivers.ParseNvidia(NvidiaJson, "NVIDIA GeForce RTX 5050 Laptop GPU")!;
        Assert.Equal("621.47", item.Version);
        Assert.Equal("NVIDIA", item.Source);
        Assert.Equal("2026/12/01", item.Date);
        Assert.Equal("1.04 GB", item.Size);
        Assert.Contains("Game Ready", item.Title);
        Assert.True(DriverUpdates.IsOfficialUrl(item.Url));
        Assert.Null(VendorDrivers.ParseNvidia("""{"Success":"0","IDS":[]}""", "x"));
    }

    [Fact]
    public void WindowsVersionBecomesNvidiaVersion()
    {
        Assert.Equal("621.47", VendorDrivers.NvidiaVersion("32.0.16.2147"));
        Assert.Equal("566.36", VendorDrivers.NvidiaVersion("32.0.15.6636"));
        Assert.Equal("581.08", VendorDrivers.NvidiaVersion("32.0.15.8108"));
        Assert.Null(VendorDrivers.NvidiaVersion("621.47"));
    }

    [Fact]
    public void ReadsTheIntelDownloadPage()
    {
        const string html = """
            <script type="application/ld+json">{"@type":"SoftwareApplication","datePublished":"2026-12-04T00:00:00"}</script>
            <a class="dc-page-available-downloads-hero-button__cta" data-href="https://downloadmirror.intel.com/934571/gfx_win_101.7095.exe">Download</a>
            <a href="https://downloadmirror.intel.com/934571/ReleaseNotes_101.7095_WHQL.pdf">Release notes</a>
            <a href="https://downloadmirror.intel.com/900001/gfx_win_101.7088.exe">older</a>
            """;
        var item = VendorDrivers.ParseIntel(html, "Intel(R) UHD Graphics")!;
        Assert.Equal("32.0.101.7095", item.Version);
        Assert.Equal("https://downloadmirror.intel.com/934571/gfx_win_101.7095.exe", item.Url);
        Assert.Equal("2026/12/04", item.Date);
        Assert.Equal("Intel", item.Source);
        Assert.Null(VendorDrivers.ParseIntel("<html>sem link</html>", "x"));
    }

    [Fact]
    public void OnlyTheGraphicsCardsAreTakenFromTheVendors()
    {
        var inventory = new List<DriverUpdates.LocalDriver>
        {
            new(@"PCI\VEN_10DE&DEV_2D19&SUBSYS_3D1A1043&REV_A1", "32.0.16.2147", false, "NVIDIA GeForce RTX 5050 Laptop GPU"),
            new(@"PCI\VEN_10DE&DEV_2D19&REV_A1", "32.0.16.2147", false, "NVIDIA GeForce RTX 5050 Laptop GPU"),
            new(@"PCI\VEN_8086&DEV_A788&REV_04", "32.0.101.7088", false, "Intel(R) UHD Graphics"),
            new(@"PCI\VEN_8086&DEV_7A70&REV_11", "10.1.1.1", false, "Intel(R) Chipset SPI"),
            new(@"PCI\VEN_10EC&DEV_8168&REV_15", "10.70.1", false, "Realtek PCIe GbE Family Controller"),
        };
        var nvidia = VendorDrivers.Gpus(inventory, "10DE");
        Assert.Single(nvidia);
        Assert.Equal("32.0.16.2147", nvidia[0].WindowsVersion);
        var intel = VendorDrivers.Gpus(inventory, "8086");
        Assert.Single(intel);                                            // o chipset fica com a ASUS
        Assert.Equal("Intel(R) UHD Graphics", intel[0].Name);

        var vendor = new[] { new DriverItem { Source = "NVIDIA", Category = "Placa de vídeo" } };
        Assert.True(VendorDrivers.CoveredBy(new DriverItem { Category = "VGA", Title = "NVIDIA Graphics Driver" }, vendor));
        Assert.False(VendorDrivers.CoveredBy(new DriverItem { Category = "VGA", Title = "Intel Graphics Driver" }, vendor));
        Assert.False(VendorDrivers.CoveredBy(new DriverItem { Category = "Audio", Title = "Realtek Audio Driver" }, vendor));
    }

    [Fact]
    public void OfficialSitesOnly()
    {
        Assert.True(DriverUpdates.IsOfficialUrl("https://dlcdnets.asus.com/pub/ASUS/nb/Drivers/x.zip"));
        Assert.True(DriverUpdates.IsOfficialUrl("https://us.download.nvidia.com/Windows/621.47/a.exe"));
        Assert.True(DriverUpdates.IsOfficialUrl("https://downloadmirror.intel.com/934571/gfx_win_101.7095.exe"));
        Assert.False(DriverUpdates.IsOfficialUrl("http://us.download.nvidia.com/a.exe"));            // sem https
        Assert.False(DriverUpdates.IsOfficialUrl("https://nvidia.com.example.org/a.exe"));
        Assert.False(DriverUpdates.IsOfficialUrl("https://fakeintel.com/a.exe"));
    }
}
