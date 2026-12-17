using System;
using System.Collections.Generic;
using System.Linq;
using PerfilCerto.Core;
using PerfilCerto.Hardware;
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
    private static BenchResult R(string label, int score, int graphics, double? cpu, double? gpu, bool ok = true, double? margin = null) =>
        new() { Label = label, Score = score, GraphicsScore = graphics, CpuW = cpu, GpuW = gpu, Ok = ok, MarginPct = margin };

    [Fact]
    public void ScoresFollowTheHarmonicMeans()
    {
        Assert.Equal(8000, Benchmark3D.GraphicsPoints(200, 200));
        Assert.Equal(5333, Benchmark3D.GraphicsPoints(100, 200));          // a média harmônica puxa para o teste mais lento
        Assert.Equal(0, Benchmark3D.GraphicsPoints(0, 200));
        Assert.Equal(8000, Benchmark3D.TotalPoints(8000, 8000));
        Assert.Equal(6957, Benchmark3D.TotalPoints(8000, 4000));            // 1 / (0,85/8000 + 0,15/4000)
        Assert.Equal(0, Benchmark3D.TotalPoints(8000, 0));
    }

    [Fact]
    public void PlanAlternatesAndSecondPassIsReversed()
    {
        string[] p = { "economia", "equilibrado", "desempenho" };
        var one = Benchmark3D.Plan(p, own: true, factory: true, passes: 1);
        Assert.Equal(new[] { "perfilcerto/economia", "fabrica/economia", "fabrica/equilibrado", "perfilcerto/equilibrado",
                             "perfilcerto/desempenho", "fabrica/desempenho" },
                     one.Select(x => x.Source + "/" + x.Profile));
        var two = Benchmark3D.Plan(p, own: true, factory: true, passes: 2);
        Assert.Equal(12, two.Count);
        Assert.Equal(one.AsEnumerable().Reverse(), two.Skip(6));
        Assert.Equal(3, Benchmark3D.Plan(p, own: true, factory: false, passes: 1).Count);
    }

    [Fact]
    public void CombineAveragesAndGivesMargin()
    {
        var a = new BenchResult { Label = "X", Ok = true, Gt1Fps = 200, Gt2Fps = 100, CpuScore = 8000, Score = 6000, GpuW = 60, CpuW = 20 };
        var b = new BenchResult { Label = "X", Ok = true, Gt1Fps = 180, Gt2Fps = 100, CpuScore = 8000, Score = 5700, GpuW = 70, CpuW = 20 };
        var c = Benchmark3D.Combine(new[] { a, b });
        Assert.Equal(190, c.Gt1Fps);
        Assert.Equal(65, c.GpuW);
        Assert.Equal(2, c.Passes);
        Assert.Equal(Math.Round(100.0 * 300 / 5850, 1), c.MarginPct);
        Assert.Equal(Benchmark3D.TotalPoints(Benchmark3D.GraphicsPoints(190, 100), 8000), c.Score);
        b.Ok = false;
        Assert.False(Benchmark3D.Combine(new[] { a, b }).Ok);                 // uma passada com problema derruba o perfil
    }

    [Fact]
    public void HeatStopKeepsTheOtherPassButArtifactsDoNot()
    {
        var ok = new BenchResult { Label = "X", Ok = true, Gt1Fps = 200, Gt2Fps = 100, CpuScore = 8000, Score = 6000 };
        var hot = new BenchResult { Label = "X", Ok = false, HeatStop = true, Reason = "geometria: A placa chegou a 93 °C" };
        var c = Benchmark3D.Combine(new[] { hot, ok });
        Assert.True(c.Ok);
        Assert.Equal(6000, c.Score);
        Assert.Contains("parou pelo calor", c.Reason);
        Assert.Null(c.MarginPct);
        var artifact = new BenchResult { Label = "X", Ok = false, Reason = "sombreamento: artefato" };
        Assert.False(Benchmark3D.Combine(new[] { ok, artifact }).Ok);
        Assert.False(Benchmark3D.Combine(new[] { hot, hot }).Ok);
    }

    [Fact]
    public void BenchmarkStopsNearTheNvidiaSlowdown()
    {
        Assert.Equal(87, Benchmark3D.GpuTempStop(null));          // sem leitura: o limite da otimização
        Assert.Equal(87, Benchmark3D.GpuTempStop(88));            // nunca abaixo de 87
        Assert.Equal(91, Benchmark3D.GpuTempStop(93));
        Assert.Equal(95, Benchmark3D.GpuTempStop(102));           // nunca acima de 95
        Assert.True(BenchTimes.Full.PerProfile > BenchTimes.Fast.PerProfile);
    }

    [Fact]
    public void PicksBestAndCallsTies()
    {
        var list = new System.Collections.Generic.List<BenchResult>
        {
            R("Economia", 900, 400, 12, null),                // placa integrada: só a CPU
            R("Equilibrado", 6500, 6400, 20, 45),
            R("Desempenho", 7000, 6900, 35, 80),
            R("Desempenho (fábrica)", 9000, 9000, 40, 90, ok: false),
        };
        var (fastest, efficient, tie) = Benchmark3D.Best(list);
        Assert.Equal("Desempenho", fastest!.Label);            // o que falhou não conta
        Assert.False(tie);                                     // 7,1% de diferença
        Assert.Equal("Equilibrado", efficient!.Label);         // 6400 / 65 W
        Assert.Contains("Maior pontuação: Desempenho", Benchmark3D.Summary(list));
        Assert.Contains("1 perfil(is) com problema", Benchmark3D.Summary(list));

        list[1].Score = 6900;                                  // 1,4%: abaixo dos 2% mínimos
        Assert.True(Benchmark3D.Best(list).Tie);
        Assert.Contains("empate técnico com Equilibrado", Benchmark3D.Summary(list));
        list[1].Score = 6700;
        list[2].MarginPct = 5;                                 // 4,3% de diferença, mas a ida e a volta diferiram 5%
        Assert.True(Benchmark3D.Best(list).Tie);
    }

    [Fact]
    public void StressNeeds97PercentAndAllLoops()
    {
        var r = new Stress3DResult { LoopsPlanned = 3 };
        foreach (int s in new[] { 1000, 990, 975 }) r.Loops.Add(new StressLoop(r.Loops.Count + 1, s, 0, 0, 70, 60, 2500));
        Assert.Equal(97.5, r.StabilityPct);
        Assert.True(r.Passed);
        Assert.StartsWith("APROVADO", Benchmark3D.StressSummary(r));
        r.Loops.Add(new StressLoop(4, 960, 0, 0, 80, 60, 2300));
        r.LoopsPlanned = 4;
        Assert.False(r.Passed);                                // 96%
        Assert.StartsWith("REPROVADO", Benchmark3D.StressSummary(r));
        r.LoopsPlanned = 20;
        Assert.StartsWith("Interrompido", Benchmark3D.StressSummary(r));
    }
}

/// <summary>
/// O teste 3D de verdade, na placa de vídeo em software do Windows (WARP), em tamanho pequeno:
/// compila os shaders, desenha os dois testes gráficos, confere os quadros e mede.
/// </summary>
public sealed class Render3DTests
{
    [Fact]
    public void BothScenesRenderDeterministicallyOnWarp()
    {
        using var r3d = Render3D.OpenSoftware(320, 180);
        r3d.MakeReference();                                   // desenha cada quadro fixo duas vezes: tem que bater
        Assert.True(r3d.HasReference);
        foreach (var scene in new[] { Render3DScene.Geometria, Render3DScene.Sombreamento })
        {
            var r = r3d.Run(scene, 4, () => default, 200, skipSeconds: 0);
            Assert.True(r.Ok, r.Detail);
            Assert.True(r.Frames > 0, $"{scene}: nenhum quadro medido");
            Assert.True(r.AvgFps > 0);
            Assert.True(r.Checks >= 1);
            Assert.Equal(0, r.Artifacts);
        }
        var pixels = r3d.ReadPixels();
        Assert.Equal(320 * 180 * 4, pixels.Length);
        Assert.Contains(pixels, b => b != 0);                  // a imagem não saiu preta
    }
}
