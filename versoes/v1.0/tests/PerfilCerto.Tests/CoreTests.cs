using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading;
using PerfilCerto.Core;
using PerfilCerto.Hardware;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>O protocolo da BIOS ASUS precisa gerar exatamente os mesmos bytes da versão Python.</summary>
public class AsusProtocolTests
{
    private static string Hex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();

    [Fact]
    public void BuildCall_MatchesPython()
    {
        Assert.Equal("44455653080000007500120002000000", Hex(AsusAcpi.BuildCall(AsusAcpi.Devs, AsusAcpi.PerformanceMode, 2)));
        Assert.Equal("44535453080000009400120000000000", Hex(AsusAcpi.BuildCall(AsusAcpi.Dsts, AsusAcpi.TempCpu)));
    }

    [Fact]
    public void FanCurve_RoundTripAndCallBytes()
    {
        byte[] raw = { 30, 40, 50, 60, 70, 80, 90, 100, 0, 10, 20, 30, 45, 60, 75, 90 };
        var curve = AsusAcpi.DecodeFanCurve(raw)!;
        Assert.Equal(8, curve.Count);
        Assert.Equal(new[] { 40, 10 }, curve[1]);
        Assert.Equal(raw, AsusAcpi.EncodeFanCurve(curve));
        Assert.Equal("4445565314000000240011001e28323c46505a64000a141e2d3c4b5a",
                     Hex(AsusAcpi.BuildCallBytes(AsusAcpi.Devs, AsusAcpi.FanCurveCpu, raw)));
        Assert.Null(AsusAcpi.DecodeFanCurve(new byte[16]));
    }

    [Fact]
    public void FanCurve_TufF16FactoryCurveWithRepeatedTemps()
    {
        // lida no TUF F16 FX608JHR (CPU, Equilibrado): 70 °C aparece quatro vezes
        var curve = AsusAcpi.DecodeFanCurve(Convert.FromHexString("3C41454646464661050A0C10151B2464"))!;
        Assert.NotNull(curve);
        Assert.Equal(new[] { 70, 36 }, curve[6]);
        Assert.Equal(new[] { 97, 100 }, curve[7]);
        var (validated, notes) = Fans.Validate(curve, curve);
        Assert.Empty(notes);
        Assert.True(Fans.Interpolate(curve, 71) > 36);
        Assert.Throws<ArgumentException>(() => Fans.Validate(Enumerable.Repeat(new[] { 30, 0 }, 8).ToList(), null));
    }

    [Fact]
    public void Decoders()
    {
        Assert.Equal(2, AsusAcpi.FanModeArg(1));      // a BIOS troca Turbo e Silencioso na leitura
        Assert.Equal(1, AsusAcpi.FanModeArg(2));
        Assert.Equal(0, AsusAcpi.FanModeArg(0));
        Assert.Equal(-65536, AsusAcpi.DecodeGet(new byte[16]));
        Assert.Equal(2400, AsusAcpi.DecodeFanRpm(24));
        Assert.Null(AsusAcpi.DecodeFanRpm(-1));
        Assert.True(AsusAcpi.ExternalDisplayFromStatus(0x11));
        Assert.False(AsusAcpi.ExternalDisplayFromStatus(0x10));
        Assert.False(AsusAcpi.ExternalDisplayFromStatus(-1));
    }
}

public class FanRuleTests
{
    private static readonly List<int[]> Floor = new()
    {
        new[] { 30, 0 }, new[] { 40, 10 }, new[] { 50, 20 }, new[] { 60, 30 },
        new[] { 70, 45 }, new[] { 80, 60 }, new[] { 90, 75 }, new[] { 100, 90 },
    };

    [Fact]
    public void FloorAndMonotonic()
    {
        var user = new List<int[]>
        {
            new[] { 30, 0 }, new[] { 40, 0 }, new[] { 50, 0 }, new[] { 60, 50 },
            new[] { 70, 40 }, new[] { 80, 40 }, new[] { 90, 100 }, new[] { 100, 100 },
        };
        var (pts, notes) = Fans.Validate(user, Floor);
        Assert.Equal(new[] { 40, 10 }, pts[1]);     // levantado ao piso do Silencioso
        Assert.Equal(new[] { 70, 50 }, pts[4]);     // não pode descer
        Assert.Equal(new[] { 80, 60 }, pts[5]);
        Assert.NotEmpty(notes);
    }

    [Fact]
    public void RejectsBadCurves()
    {
        var flat = new List<int[]>();
        for (int i = 0; i < 8; i++) flat.Add(new[] { 30, 0 });
        Assert.Throws<ArgumentException>(() => Fans.Validate(flat, Floor));
        Assert.Throws<ArgumentException>(() => Fans.Validate(flat.GetRange(0, 7), Floor));
    }

    [Fact]
    public void Interpolates() => Assert.Equal(52.5, Fans.Interpolate(Floor, 75));
}

/// <summary>O config.json é compartilhado com a versão Python.</summary>
public class ConfigTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pc-test-" + Guid.NewGuid().ToString("N"));
    private string File => Path.Combine(_dir, "config.json");

    public ConfigTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    // Trecho real gravado pela versão Python 0.5 (perfis do TUF F16 de teste).
    private const string PythonConfig = """
    {
      "profiles": {
        "economia": {"name": "economia", "boost_mode": 0, "epp": 80, "sched": 4, "core_offset": 270, "mem_offset": 400,
                     "gpu_clock_cap_mhz": 1530, "asus_mode": 2, "cpu_pl1_w": 0, "cpu_pl2_w": 0, "cpu_freq_cap_mhz": 0,
                     "scheme_guid": "11111111-2222-3333-4444-555555555555", "fan_cpu": null, "fan_gpu": null},
        "equilibrado": {"name": "equilibrado", "boost_mode": 4, "epp": 50, "sched": 5, "core_offset": 270, "mem_offset": 400,
                        "gpu_clock_cap_mhz": 2754, "asus_mode": 0, "scheme_guid": ""},
        "desempenho": {"name": "desempenho", "boost_mode": 2, "epp": 0, "sched": 5, "core_offset": 270, "mem_offset": 400,
                       "gpu_clock_cap_mhz": 0, "asus_mode": 1, "scheme_guid": ""}
      },
      "perfil_ativo": "economia",
      "eco_gpu_economia": true,
      "formato_perfis": 4,
      "fonte": "fabrica",
      "chave_que_so_o_python_conhece": [1, 2, 3]
    }
    """;

    [Fact]
    public void ReadsPythonConfig()
    {
        System.IO.File.WriteAllText(File, PythonConfig);
        var cfg = Config.Load(File);
        Assert.Equal(3, cfg.Profiles.Count);
        var eco = cfg.Profiles["economia"];
        Assert.Equal((0, 80, 270, 1530, 2), (eco.BoostMode, eco.Epp, eco.CoreOffset, eco.GpuClockCapMhz, eco.AsusMode!.Value));
        Assert.Equal("economia", cfg.ActiveProfile);
        Assert.Equal(Config.SourceFactory, cfg.Source);
        Assert.True(cfg.EcoGpuInEconomy);
        Assert.Null(cfg.Manual);
        Assert.Equal(4, (int)cfg.Root["formato_perfis"]!);
    }

    [Fact]
    public void KeepsUnknownKeysWhenSaving()
    {
        System.IO.File.WriteAllText(File, PythonConfig);
        var cfg = Config.Load(File);
        cfg.ActiveProfile = "desempenho";
        cfg.Save();
        var root = (JsonObject)JsonNode.Parse(System.IO.File.ReadAllText(File))!;
        Assert.Equal("desempenho", (string?)root["perfil_ativo"]);
        Assert.NotNull(root["chave_que_so_o_python_conhece"]);
        Assert.Equal(3, ((JsonObject)root["profiles"]!).Count);
    }

    [Fact]
    public void ResolvesBySource()
    {
        System.IO.File.WriteAllText(File, PythonConfig);
        var cfg = Config.Load(File);
        var f = ProfileService.Resolve("economia", cfg)!;        // fonte "fabrica"
        Assert.Equal((0, 0, 2), (f.CoreOffset, f.GpuClockCapMhz, f.AsusMode!.Value));
        Assert.Equal(PowerPlans.Balanced.ToString(), f.SchemeGuid);
        cfg.Source = Config.SourcePerfilCerto;
        Assert.Equal(270, ProfileService.Resolve("economia", cfg)!.CoreOffset);
        Assert.Null(ProfileService.Resolve("manual", cfg));
    }

    [Fact]
    public void FactoryCurvesRoundTrip()
    {
        var cfg = Config.Load(File);
        var curves = new Dictionary<int, Dictionary<string, List<int[]>>>
        {
            [2] = new() { ["cpu"] = new List<int[]> { new[] { 30, 0 } }, ["gpu"] = new List<int[]> { new[] { 30, 5 } } },
        };
        cfg.FactoryCurves = curves;
        cfg.Save();
        var back = Config.Load(File).FactoryCurves!;
        Assert.Equal(new[] { 30, 5 }, back[2]["gpu"][0]);
    }

    // -- não perder as configurações -------------------------------------------------------
    private JsonObject OnDisk() => (JsonObject)JsonNode.Parse(System.IO.File.ReadAllText(File))!;

    [Theory]
    [InlineData("{ \"perfil_ativo\": \"econ")]      // gravação cortada no meio
    [InlineData("")]
    [InlineData("[1, 2]")]                          // JSON válido, mas não é uma configuração
    public void CorruptFileIsCopiedBeforeBeingReplaced(string bad)
    {
        System.IO.File.WriteAllText(File, bad);
        var cfg = Config.Load(File);
        cfg.ActiveProfile = "desempenho";
        cfg.Save();
        cfg.ChargeLimit = 80;
        cfg.Save();                                 // o arquivo já está bom: não copia de novo
        string copy = Assert.Single(Directory.GetFiles(_dir, "config.json.ruim-*"));
        Assert.Equal(bad, System.IO.File.ReadAllText(copy));
        Assert.Equal("desempenho", (string?)OnDisk()["perfil_ativo"]);
        Assert.Equal(80, (int)OnDisk()["limite_carga"]!);
    }

    [Fact]
    public void FileCorruptedAfterLoadingKeepsWhatWasLoaded()
    {
        System.IO.File.WriteAllText(File, PythonConfig);
        var cfg = Config.Load(File);
        System.IO.File.WriteAllText(File, "{ ruim");
        cfg.ActiveProfile = "desempenho";
        cfg.Save();
        Assert.Single(Directory.GetFiles(_dir, "config.json.ruim-*"));
        Assert.Equal(3, Config.Load(File).Profiles.Count);
        Assert.Equal("desempenho", Config.Load(File).ActiveProfile);
    }

    [Fact]
    public void UnreadableFileIsNeverReplacedByAnEmptyOne()
    {
        System.IO.File.WriteAllText(File, PythonConfig);
        Config cfg;
        using (new FileStream(File, FileMode.Open, FileAccess.Read, FileShare.None))
            cfg = Config.Load(File);
        cfg.ActiveProfile = "desempenho";
        Assert.Throws<IOException>(cfg.EnsureRead);
        Assert.Throws<IOException>(cfg.Save);       // o programa trabalhou sem ver os dados: não grava
        Assert.Equal(PythonConfig, System.IO.File.ReadAllText(File));
    }

    [Fact]
    public void TrySaveReturnsTheMessageForTheScreen()
    {
        System.IO.File.WriteAllText(File, PythonConfig);
        var cfg = Config.Load(File);
        cfg.ActiveProfile = "desempenho";
        using (new FileStream(File, FileMode.Open, FileAccess.Read, FileShare.None))      // não deixa ler
            Assert.Contains("tente de novo", cfg.TrySave());
        using (new FileStream(File, FileMode.Open, FileAccess.Read, FileShare.Read))      // deixa ler, mas não trocar
            Assert.Contains("tente de novo", cfg.TrySave());
        Assert.Equal(PythonConfig, System.IO.File.ReadAllText(File));
        Assert.Null(cfg.TrySave());                 // solto, a mesma cópia grava
        Assert.Equal("desempenho", Config.Load(File).ActiveProfile);
    }

    [Fact]
    public void ReadOnlyFileIsExplainedInPortuguese()
    {
        System.IO.File.WriteAllText(File, PythonConfig);
        var cfg = Config.Load(File);
        cfg.ActiveProfile = "desempenho";
        System.IO.File.SetAttributes(File, FileAttributes.ReadOnly);
        string? problem;
        try { problem = cfg.TrySave(); }
        finally { System.IO.File.SetAttributes(File, FileAttributes.Normal); }
        Assert.Contains("somente leitura", problem);
        Assert.DoesNotContain("denied", problem);
        Assert.Equal(PythonConfig, System.IO.File.ReadAllText(File));
    }

    [Theory]
    [InlineData(32, "outro programa")]
    [InlineData(33, "outro programa")]
    [InlineData(112, "disco está cheio")]
    public void WindowsFileErrorsAreExplainedInPortuguese(int code, string expected) =>
        Assert.Contains(expected, Files.Reason(new IOException("in English", unchecked((int)0x80070000) | code)));

    [Fact]
    public void ShortLockIsWaitedOut()
    {
        System.IO.File.WriteAllText(File, PythonConfig);
        var locked = new FileStream(File, FileMode.Open, FileAccess.Read, FileShare.None);
        var release = new Thread(() => { Thread.Sleep(30); locked.Dispose(); });
        release.Start();
        var cfg = Config.Load(File);
        release.Join();
        Assert.Equal(3, cfg.Profiles.Count);
    }

    [Fact]
    public void SavingAnOldCopyKeepsChangesMadeMeanwhile()
    {
        System.IO.File.WriteAllText(File, PythonConfig);
        var old = Config.Load(File);                // a troca de perfil lê...
        var other = Config.Load(File);              // ...e a janela muda outras coisas no meio
        other.ChargeLimit = 60;
        other.EcoGpuInEconomy = false;
        other.Root.Remove("chave_que_so_o_python_conhece");
        var profiles = other.Profiles;
        profiles["economia"].Epp = 90;
        other.SetProfiles(profiles);
        other.Save();
        old.Root["profiles"]!["equilibrado"]!["epp"] = 40;
        old.ActiveProfile = "desempenho";
        old.Save();

        var now = Config.Load(File);
        Assert.Equal((60, false, "desempenho"), (now.ChargeLimit!.Value, now.EcoGpuInEconomy, now.ActiveProfile));
        Assert.False(now.Root.ContainsKey("chave_que_so_o_python_conhece"));
        Assert.Equal((90, 40), (now.Profiles["economia"].Epp, now.Profiles["equilibrado"].Epp));

        other.EcoGpuInEconomy = true;               // a cópia que já gravou continua valendo
        other.Save();
        Assert.Equal("desempenho", Config.Load(File).ActiveProfile);
        Assert.True(Config.Load(File).EcoGpuInEconomy);
    }

    [Fact]
    public void SimultaneousUpdatesAreNotLost()
    {
        System.IO.File.WriteAllText(File, PythonConfig);
        Exception? failure = null;                  // exceção solta numa thread derrubaria todos os testes
        var threads = Enumerable.Range(0, 8).Select(t => new Thread(() =>
        {
            try
            {
                for (int i = 0; i < 10; i++)
                {
                    var cfg = Config.Load(File);
                    cfg.SetBool($"teste_{t}_{i}", true);
                    cfg.Save();
                }
            }
            catch (Exception ex) { failure = ex; }
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        Assert.Null(failure);
        Assert.Equal(80, OnDisk().Count(kv => kv.Key.StartsWith("teste_")));
        Assert.Equal(3, Config.Load(File).Profiles.Count);
    }
}

public class UpdaterTests
{
    [Theory]
    [InlineData("1.0.0-alpha.2", "1.0.0-alpha.1", 1)]
    [InlineData("1.0.0-alpha.10", "1.0.0-alpha.9", 1)]
    [InlineData("1.0.0", "1.0.0-alpha.9", 1)]
    [InlineData("1.0.0-beta.1", "1.0.0-alpha.5", 1)]
    [InlineData("1.0.1", "1.0.0", 1)]
    [InlineData("v1.0.0-alpha.2", "1.0.0-alpha.2", 0)]
    [InlineData("1.0.0-alpha.1", "1.0.0", -1)]
    public void ComparesVersions(string a, string b, int sign) =>
        Assert.Equal(sign, Math.Sign(Updater.Compare(a, b)));

    [Fact]
    public void ExtractsHashFromUtf8AndUtf16()
    {
        const string h = "4D0A9E6F2B1C3D4E5F60718293A4B5C6D7E8F90112233445566778899AABBCCD";
        Assert.Equal(h, Updater.ExtractHash(System.Text.Encoding.UTF8.GetBytes(h.ToLowerInvariant() + "\r\n")));
        var utf16 = new List<byte> { 0xFF, 0xFE };
        utf16.AddRange(System.Text.Encoding.Unicode.GetBytes(h + "\r\n"));
        Assert.Equal(h, Updater.ExtractHash(utf16.ToArray()));
        Assert.Throws<InvalidOperationException>(() => Updater.ExtractHash(new byte[] { 1, 2, 3 }));
    }
}

public class DiagnosticsTests
{
    private static Check C(string nome, string estado, bool naoTestado = false) =>
        new() { Grupo = "g", Nome = nome, Estado = estado, NaoTestado = naoTestado };

    [Fact]
    public void WorkIsDeterministic()
    {
        Assert.Equal(CpuLoad.Work(3, 10_000), CpuLoad.Work(3, 10_000));
        Assert.NotEqual(CpuLoad.Work(3, 10_000), CpuLoad.Work(4, 10_000));
    }

    [Fact]
    public void UntestedChecksKeepThePreviousCapability()
    {
        var checks = new List<Check>
        {
            C("Administrador", Check.Ok), C("Driver NVIDIA (NVML)", Check.NA, true), C("Ajuste de offset", Check.NA, true),
            C("Limite de clock", Check.NA, true), C("Teste curto (CUDA)", Check.NA, true), C("Planos de energia", Check.Aviso),
            C("Bandeja", Check.Ok), C("Modos da ASUS", Check.Falha),
        };
        var previous = new System.Text.Json.Nodes.JsonObject { ["otimizacao_gpu"] = true, ["limite_clock_gpu"] = false };
        var caps = Diagnostics.ComputeCapabilities(checks, previous);
        Assert.True(caps["otimizacao_gpu"]);        // do diagnóstico anterior
        Assert.False(caps["limite_clock_gpu"]);     // do diagnóstico anterior
        Assert.True(caps["monitor_gpu"]);           // não testado e sem anterior: tudo é tentado
        Assert.True(caps["perfis_cpu"]);            // aviso ainda libera
        Assert.False(caps["asus_modos"]);
        Assert.True(caps["bandeja"]);
        Assert.False(caps["consumo_cpu"]);          // verificação ausente = não liberado
    }

    [Fact]
    public void TextMatchesThePythonFormat()
    {
        var r = new DiagnosticReport("x", "1.0.0", "2026-12-13T22:30:00", "avisos", "1 ok, 1 avisos, 0 falhas, 0 não se aplicam.",
            new List<Check> { C("Windows", Check.Ok), C("Admin", Check.Aviso) }, new Dictionary<string, bool> { ["bandeja"] = true });
        string t = Diagnostics.Text(r);
        Assert.Contains("  [   OK] Windows: ", t);
        Assert.Contains("  [AVISO] Admin: ", t);
        Assert.Contains("  sim  bandeja", t);
    }
}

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

public class UpdaterNetworkTests
{
    [Fact]
    public void NoInternetIsExplainedAndRetried()
    {
        var ex = new System.Net.Http.HttpRequestException("Este host não é conhecido.",
            new System.Net.Sockets.SocketException(11001));
        Assert.True(Updater.IsNetwork(ex));
        Assert.StartsWith("Sem conexão com a internet", Updater.Explain(ex));
        var notFound = new System.Net.Http.HttpRequestException("404", null, System.Net.HttpStatusCode.NotFound);
        Assert.False(Updater.IsNetwork(notFound));
    }
}

public sealed class BalancedFanCurveTests
{
    // Curvas de fábrica lidas da BIOS do FX608JHR (config.json, 17/12): 0 Equilibrado, 1 Turbo, 2 Silencioso.
    private static readonly List<int[]> SilentCpu = new() { new[] { 60, 1 }, new[] { 64, 5 }, new[] { 65, 12 }, new[] { 65, 21 }, new[] { 65, 27 }, new[] { 65, 27 }, new[] { 65, 27 }, new[] { 97, 100 } };
    private static readonly List<int[]> SilentGpu = new() { new[] { 60, 1 }, new[] { 64, 3 }, new[] { 65, 13 }, new[] { 65, 22 }, new[] { 65, 29 }, new[] { 65, 29 }, new[] { 65, 29 }, new[] { 97, 100 } };
    private static readonly List<int[]> TurboGpu = new() { new[] { 40, 13 }, new[] { 58, 22 }, new[] { 64, 38 }, new[] { 68, 45 }, new[] { 70, 68 }, new[] { 70, 86 }, new[] { 70, 98 }, new[] { 95, 100 } };

    [Fact]
    public void BalancedCurvesAreValidAboveSilentAndBelowTurbo()
    {
        foreach (var (curve, floor) in new[] { (Fans.BalancedCpu(), SilentCpu), (Fans.BalancedGpu(), SilentGpu) })
        {
            var (pts, notes) = Fans.Validate(curve, floor);
            Assert.Empty(notes);                                   // já acima do Silencioso e sem descer
            Assert.Equal(curve.Select(p => p[1]), pts.Select(p => p[1]));
        }
        foreach (int t in new[] { 75, 80, 85 })                    // onde a placa esquentava: bem mais forte que o Silencioso
            Assert.True(Fans.Interpolate(Fans.BalancedGpu(), t) >= Fans.Interpolate(SilentGpu, t) + 8, $"{t} °C");
        foreach (int t in new[] { 55, 60, 65, 70, 75, 80, 85 })    // e nunca mais forte que o Turbo
            Assert.True(Fans.Interpolate(Fans.BalancedGpu(), t) <= Fans.Interpolate(TurboGpu, t) + 0.01, $"{t} °C");
        Assert.True(Fans.Interpolate(Fans.BalancedGpu(), 55) <= 5); // parado, quase silencioso
    }
}

public sealed class TestedModelTests
{
    [Fact]
    public void OnlyTheFx608JhrMayWrite()
    {
        Assert.True(TestedModel.IsTested("FX608JHR.312", "ASUS TUF Gaming F16 FX608JHR_FX608JHR"));
        Assert.True(TestedModel.IsTested("FX608JHR.315", null));                  // BIOS nova do mesmo modelo
        Assert.True(TestedModel.IsTested(null, "ASUS TUF Gaming F16 FX608JHR"));
        Assert.False(TestedModel.IsTested("FA507NV.310", "ASUS TUF Gaming A15 FA507NV"));
        Assert.False(TestedModel.IsTested("GA403UV.304", "ROG Zephyrus G14"));
        Assert.False(TestedModel.IsTested(null, null));                           // sem como saber: só leitura
        Assert.Contains("FX608JHR", TestedModel.AsusBasicsText);
        Assert.Contains("FX608JHR", TestedModel.ReadOnlyText);
        // Vale em qualquer PC: o aviso só fica vazio onde tudo está liberado (o próprio FX608JHR)
        Assert.Equal(TestedModel.WritesAllowed, TestedModel.BlockedText.Length == 0);
    }

    [Fact]
    public void OtherAsusGetsOnlyFactoryProfilesAndOtherBrandsOnlyRead()
    {
        Assert.Equal(Access.Full, TestedModel.LevelFor("FX608JHR.312", null, "ASUSTeK COMPUTER INC.", null));
        Assert.Equal(Access.AsusBasics, TestedModel.LevelFor("FA507NV.310", "ASUS TUF Gaming A15", "ASUSTeK COMPUTER INC.", 10));
        Assert.Equal(Access.ReadOnly, TestedModel.LevelFor("1.20.0", "Legion 5", "LENOVO", 10));
        Assert.Equal(Access.ReadOnly, TestedModel.LevelFor(null, null, null, null));
        Assert.Contains("perfis de fábrica", TestedModel.AsusBasicsText);
        Assert.Contains("não é da ASUS", TestedModel.ReadOnlyText);
    }

    [Theory]
    [InlineData(3)]            // PC de mesa
    [InlineData(35)]           // mini PC
    [InlineData(null)]         // sem como saber
    public void AsusDesktopOnlyReads(int? enclosure) =>
        Assert.Equal(Access.ReadOnly, TestedModel.LevelFor("1805", "PRIME B550M-A", "ASUS", enclosure));
}

public sealed class SendReportTests
{
    private static string Build(string log, string user = "maria", string machine = "PC-DA-MARIA") =>
        SendReport.Build(new DiagnosticReport("x", "1.0", "2026-12-30T10:00:00", "ok", "1 ok", new List<Check>
            {
                new() { Grupo = "Sistema", Nome = "Pasta de dados", Estado = Check.Ok, Detalhe = @"C:\Users\Maria\AppData\Local\PerfilCerto" },
            }, new Dictionary<string, bool>()),
            new[] { "Placa-mãe: ASUS PRIME B550M-A" }, new[] { ("Registro da janela", log) }, user, machine);

    [Fact]
    public void HasTheComputerTheDiagnosticAndTheLog()
    {
        string text = Build("2026-12-30 10:00:01 [v1 ERRO] sensor não respondeu");
        Assert.Contains("PRIME B550M-A", text);
        Assert.Contains("[   OK] Pasta de dados", text);
        Assert.Contains("sensor não respondeu", text);
    }

    [Fact]
    public void RemovesWhatIdentifiesThePersonOrTheDevice()
    {
        string text = Build(@"abriu c:\users\MARIA\Videos em PC-DA-MARIA para maria; {""p"":""C:\\Users\\Maria\\x""} " +
                            @"maria@exemplo.com S-1-5-21-111-222-333-1001 AA:BB:CC:DD:EE:FF USB\VID_0B05&PID_19B6\SERIE123 fim");
        foreach (string secret in new[] { "maria", "exemplo.com", "111-222", "AA:BB", "SERIE123" })
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("VID_0B05&PID_19B6", text);
        Assert.Contains("fim", text);
    }

    [Fact]
    public void ALogThatJustRolledOverStillBringsTheOldLines()
    {
        string dir = Directory.CreateTempSubdirectory("pc-test-").FullName;
        try
        {
            string file = Path.Combine(dir, "perfilcerto.log");
            File.WriteAllLines(file + ".1", Enumerable.Range(0, 2000).Select(i => $"antiga {i}"));
            File.WriteAllText(file, "nova");
            string[] lines = SendReport.Tail(file).Split(Environment.NewLine);
            Assert.Equal(1500, lines.Length);
            Assert.Equal(("antiga 1999", "nova"), (lines[^2], lines[^1]));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void AnAccountNamedAsusDoesNotEraseTheBrand()
    {
        string text = Build(@"C:\Users\asus\x", user: "asus", machine: "ASUS");
        Assert.Contains("ASUS PRIME", text);
        Assert.DoesNotContain(@"Users\asus", text);
    }
}
