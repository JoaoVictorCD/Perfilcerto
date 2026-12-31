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
