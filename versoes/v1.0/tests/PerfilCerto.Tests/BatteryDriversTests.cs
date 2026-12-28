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
    public void TheBatteryQueryIsReadToTheEnd()     // largar no meio enche o registro WMI-Activity do Windows de avisos 5858
    {
        int finished = 0;
        IEnumerable<object?> Answers()
        {
            yield return null;
            yield return 83680u;
            yield return 1u;
            finished++;
        }
        Assert.Equal(83680, Battery.FirstInt(Answers()));
        Assert.Equal(1, finished);
    }

    [Fact]
    public void ABatteryWithoutAnswerHasNoValue()
    {
        Assert.Null(Battery.FirstInt([]));
        Assert.Null(Battery.FirstInt([null, null]));
    }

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

    [Fact]
    public void ExplainsWhatCannotBeCompared()
    {
        var inventory = new List<DriverUpdates.LocalDriver>
        {
            new(@"PCI\VEN_10EC&DEV_C852&SUBSYS_00B51E26", "6001.16.174.103", false, "Realtek Wi-Fi"),
        };
        var intelWifi = new DriverItem { Title = "Intel Wireless LAN", Version = "24.50.0.4", HardwareIds = new[] { @"PCI\VEN_8086&DEV_2725" } };
        DriverUpdates.Resolve(intelWifi, "312", inventory);
        Assert.Equal("sem-peca", intelWifi.Status);                     // o Wi-Fi deste é Realtek

        var store = new DriverItem { Title = "Realtek Codec Console Application", Version = "latest ersion" };
        DriverUpdates.Resolve(store, "312", inventory);
        Assert.Equal("loja", store.Status);

        var app = new DriverItem { Title = "TX Mascot", Version = "4.3.1" };
        DriverUpdates.Resolve(app, "312", inventory);
        Assert.Equal("nao-detectado", app.Status);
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
        Assert.Equal(8000, BenchScore.GraphicsPoints(200, 200));
        Assert.Equal(5333, BenchScore.GraphicsPoints(100, 200));          // a média harmônica puxa para o teste mais lento
        Assert.Equal(0, BenchScore.GraphicsPoints(0, 200));
        Assert.Equal(8000, BenchScore.TotalPoints(8000, 8000));
        Assert.Equal(6957, BenchScore.TotalPoints(8000, 4000));            // 1 / (0,85/8000 + 0,15/4000)
        Assert.Equal(0, BenchScore.TotalPoints(8000, 0));
    }

    [Fact]
    public void PlanAlternatesAndSecondPassIsReversed()
    {
        string[] p = { "economia", "equilibrado", "desempenho" };
        var one = BenchScore.Plan(p, own: true, factory: true, passes: 1);
        Assert.Equal(new[] { "perfilcerto/economia", "fabrica/economia", "fabrica/equilibrado", "perfilcerto/equilibrado",
                             "perfilcerto/desempenho", "fabrica/desempenho" },
                     one.Select(x => x.Source + "/" + x.Profile));
        var two = BenchScore.Plan(p, own: true, factory: true, passes: 2);
        Assert.Equal(12, two.Count);
        Assert.Equal(one.AsEnumerable().Reverse(), two.Skip(6));
        Assert.Equal(3, BenchScore.Plan(p, own: true, factory: false, passes: 1).Count);
    }

    [Fact]
    public void CombineAveragesAndGivesMargin()
    {
        var a = new BenchResult { Label = "X", Ok = true, Gt1Fps = 200, Gt2Fps = 100, CpuScore = 8000, Score = 6000, GpuW = 60, CpuW = 20 };
        var b = new BenchResult { Label = "X", Ok = true, Gt1Fps = 180, Gt2Fps = 100, CpuScore = 8000, Score = 5700, GpuW = 70, CpuW = 20 };
        var c = BenchScore.Combine(new[] { a, b });
        Assert.Equal(190, c.Gt1Fps);
        Assert.Equal(65, c.GpuW);
        Assert.Equal(2, c.Passes);
        Assert.Equal(Math.Round(100.0 * 300 / 5850, 1), c.MarginPct);
        Assert.Equal(BenchScore.TotalPoints(BenchScore.GraphicsPoints(190, 100), 8000), c.Score);
        b.Ok = false;
        Assert.False(BenchScore.Combine(new[] { a, b }).Ok);                 // uma passada com problema derruba o perfil
    }

    [Fact]
    public void HeatStopKeepsTheOtherPassButArtifactsDoNot()
    {
        var ok = new BenchResult { Label = "X", Ok = true, Gt1Fps = 200, Gt2Fps = 100, CpuScore = 8000, Score = 6000 };
        var hot = new BenchResult { Label = "X", Ok = false, HeatStop = true, Reason = "geometria: A placa chegou a 93 °C" };
        var c = BenchScore.Combine(new[] { hot, ok });
        Assert.True(c.Ok);
        Assert.Equal(6000, c.Score);
        Assert.Contains("parou pelo calor", c.Reason);
        Assert.Null(c.MarginPct);
        var artifact = new BenchResult { Label = "X", Ok = false, Reason = "sombreamento: artefato" };
        Assert.False(BenchScore.Combine(new[] { ok, artifact }).Ok);
        Assert.False(BenchScore.Combine(new[] { hot, hot }).Ok);
    }

    [Fact]
    public void BenchmarkStopsNearTheNvidiaSlowdown()
    {
        Assert.Equal(87, BenchScore.GpuTempStop(null));          // sem leitura: o limite da otimização
        Assert.Equal(87, BenchScore.GpuTempStop(88));            // nunca abaixo de 87
        Assert.Equal(91, BenchScore.GpuTempStop(93));
        Assert.Equal(95, BenchScore.GpuTempStop(102));           // nunca acima de 95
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
        var (fastest, efficient, tie) = BenchScore.Best(list);
        Assert.Equal("Desempenho", fastest!.Label);            // o que falhou não conta
        Assert.False(tie);                                     // 7,1% de diferença
        Assert.Equal("Equilibrado", efficient!.Label);         // 6400 / 65 W
        Assert.Contains("Maior pontuação: Desempenho", BenchScore.Summary(list));
        Assert.Contains("1 perfil(is) com problema", BenchScore.Summary(list));

        list[1].Score = 6900;                                  // 1,4%: abaixo dos 2% mínimos
        Assert.True(BenchScore.Best(list).Tie);
        Assert.Contains("empate técnico com Equilibrado", BenchScore.Summary(list));
        list[1].Score = 6700;
        list[2].MarginPct = 5;                                 // 4,3% de diferença, mas a ida e a volta diferiram 5%
        Assert.True(BenchScore.Best(list).Tie);
    }

    [Fact]
    public void StressNeeds97PercentAndAllLoops()
    {
        var r = new Stress3DResult { LoopsPlanned = 3 };
        foreach (int s in new[] { 1000, 990, 975 }) r.Loops.Add(new StressLoop(r.Loops.Count + 1, s, 0, 0, 70, 60, 2500));
        Assert.Equal(97.5, r.StabilityPct);
        Assert.True(r.Passed);
        Assert.StartsWith("APROVADO", BenchScore.StressSummary(r));
        r.Loops.Add(new StressLoop(4, 960, 0, 0, 80, 60, 2300));
        r.LoopsPlanned = 4;
        Assert.False(r.Passed);                                // 96%
        Assert.StartsWith("REPROVADO", BenchScore.StressSummary(r));
        r.LoopsPlanned = 20;
        Assert.StartsWith("Interrompido", BenchScore.StressSummary(r));
    }
}

public sealed class ProfileGoalsTests
{
    private static BenchResult B(string profile, string source, int score, double totalW, double lightW, double response,
                                 double onTime = 100, double low = 100, int temp = 70) =>
        new()
        {
            Profile = profile, Source = source, Label = profile + "/" + source, Ok = true, Score = score, GraphicsScore = score,
            CpuW = totalW / 2, GpuW = totalW / 2, LightW = lightW, ResponseMs = response, LightOnTimePct = onTime, LowFps = low,
            GpuTemp = temp, GpuStopC = 91,
        };

    [Fact]
    public void EconomyIsJudgedByConsumptionWithAMinimumOfResponsiveness()
    {
        var list = new List<BenchResult>
        {
            B("economia", "perfilcerto", 1200, 14, 6, 20),       // integrada: gasta pouco, resposta 2x
            B("economia", "fabrica", 12000, 70, 15, 12),
            B("desempenho", "perfilcerto", 15000, 100, 20, 10),
        };
        var goals = ProfileGoals.Evaluate(list);
        var own = goals.Single(g => g.Result.Label == "economia/perfilcerto");
        var factory = goals.Single(g => g.Result.Label == "economia/fabrica");
        Assert.True(own.Gate);
        Assert.True(own.Grade > factory.Grade);                 // a pontuação 3D baixa não pesa contra o Economia
        Assert.Equal("ATINGIU", own.Verdict);                   // 0,6*1 + 0,2*1 + 0,2*0,5 = 90

        list[0].ResponseMs = 35;                                // 3,5x o mais rápido: lento demais até para coisas simples
        Assert.False(ProfileGoals.Evaluate(list).Single(g => g.Result.Label == "economia/perfilcerto").Gate);
        list[0].ResponseMs = 20;
        list[0].LightOnTimePct = 80;                            // não segurou 60 FPS
        var slow = ProfileGoals.Evaluate(list).Single(g => g.Result.Label == "economia/perfilcerto");
        Assert.Equal("NÃO ATINGIU", slow.Verdict);
        Assert.Contains("60 FPS", slow.GateText);
    }

    [Fact]
    public void BalancedNeedsMostOfThePerformanceAndRewardsEfficiency()
    {
        var list = new List<BenchResult>
        {
            B("equilibrado", "perfilcerto", 13000, 75, 10, 11, temp: 75),
            B("equilibrado", "fabrica", 12000, 95, 12, 11, temp: 87),
            B("desempenho", "perfilcerto", 15000, 100, 20, 10),
            B("economia", "perfilcerto", 1200, 14, 6, 20),
        };
        var goals = ProfileGoals.Evaluate(list);
        var own = goals.Single(g => g.Result.Label == "equilibrado/perfilcerto");
        var factory = goals.Single(g => g.Result.Label == "equilibrado/fabrica");
        Assert.True(own.Gate);                                  // 86,7% de 15000
        Assert.False(factory.Gate);                             // 80%
        Assert.True(own.Grade > factory.Grade);
        Assert.Contains("Equilibrado: equilibrado/perfilcerto", ProfileGoals.Summary(goals));
    }

    [Fact]
    public void PerformanceIsJudgedByScoreSmoothnessAndHeadroom()
    {
        var list = new List<BenchResult>
        {
            B("desempenho", "perfilcerto", 15500, 100, 20, 10, low: 290, temp: 80),
            B("desempenho", "fabrica", 15000, 100, 20, 10, low: 289, temp: 84),
        };
        var goals = ProfileGoals.Evaluate(list);
        Assert.Equal(100 * 0.65 + 100 * 0.2 + 100 * 0.15 * (91 - 80) / 16.0, goals[0].Grade, 0);
        Assert.True(goals[0].Grade > goals[1].Grade);
        list[0].Reason = "só uma passada valeu; a outra parou pelo calor";
        Assert.False(ProfileGoals.Evaluate(list)[0].Gate);
        Assert.Empty(ProfileGoals.Evaluate(new List<BenchResult> { new() { Profile = "manual", Ok = true, Score = 1 } }));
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
        var paced = r3d.RunPaced(Render3DScene.Leve, 2, 10, skipSeconds: 0.5);  // 10 FPS: o WARP dá conta
        Assert.True(paced.Frames > 5, $"{paced.Frames} quadros no ritmo");
        Assert.True(paced.Frames < 25);                       // o ritmo segura: não desenha correndo
        var pixels = r3d.ReadPixels();
        Assert.Equal(320 * 180 * 4, pixels.Length);
        Assert.Contains(pixels, b => b != 0);                  // a imagem não saiu preta
        var preview = r3d.ReadPreview();                       // prévia da janela: 1/4 em cada lado
        Assert.Equal(80 * 45 * 4, preview.Length);
        Assert.Contains(preview, b => b != 0);
        Assert.Equal(pixels[..4], preview[..4]);                // o primeiro pixel é o mesmo
    }
}
