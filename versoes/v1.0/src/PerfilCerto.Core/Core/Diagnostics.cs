using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using Microsoft.Win32;
using PerfilCerto.Hardware;

namespace PerfilCerto.Core;

/// <summary>Uma verificação do diagnóstico (mesmos campos da versão Python).</summary>
public sealed class Check
{
    public const string Ok = "ok", Aviso = "aviso", Falha = "falha", NA = "n/a";
    public string Grupo { get; init; } = "";
    public string Nome { get; init; } = "";
    public string Estado { get; set; } = NA;
    public string Detalhe { get; set; } = "";
    public string Afeta { get; init; } = "";
    public double Segundos { get; set; }
    /// <summary>Não foi testado agora (placa desligada, ou o teste ainda não existe na v1):
    /// as funções que dependem dele mantêm o resultado do diagnóstico anterior.</summary>
    public bool NaoTestado { get; set; }

    public JsonObject ToJson() => new()
    {
        ["grupo"] = Grupo, ["nome"] = Nome, ["estado"] = Estado, ["detalhe"] = Detalhe,
        ["afeta"] = Afeta, ["segundos"] = Math.Round(Segundos, 1),
    };

    public static Check FromJson(JsonNode n) => new()
    {
        Grupo = (string?)n["grupo"] ?? "", Nome = (string?)n["nome"] ?? "",
        Estado = (string?)n["estado"] ?? NA, Detalhe = (string?)n["detalhe"] ?? "",
        Afeta = (string?)n["afeta"] ?? "", Segundos = n["segundos"]?.GetValue<double>() ?? 0,
    };
}

/// <summary>Um diagnóstico gravado em relatorios/AAAA-MM-DD_HHMMSS (o mesmo formato da versão Python).</summary>
public sealed record DiagnosticReport(string Folder, string Version, string Started, string Result, string Message,
                                      List<Check> Checks, Dictionary<string, bool> Capabilities)
{
    public string TextFile => Path.Combine(Folder, "relatorio.txt");
}

/// <summary>
/// Diagnóstico rápido: confere quais funções do PerfilCerto funcionam neste PC.
/// Leva uns 15 segundos e NÃO otimiza nada. As leituras só leem; as poucas escritas
/// regravam o valor que já estava em uso (offset da GPU) ou são desfeitas na hora
/// (limite de clock). O resultado vira capacidades.json e um relatório.
/// </summary>
public sealed class Diagnostics
{
    private readonly AsusAcpi? _asus;
    private readonly GpuHolder _gpu;
    private readonly string _version;
    private readonly Dictionary<string, object> _vals = new();
    private Nvml? _nvml;

    public Diagnostics(AsusAcpi? asus, GpuHolder gpu, string version)
    {
        _asus = asus;
        _gpu = gpu;
        _version = version;
    }

    private delegate (string Estado, string Detalhe) CheckFn();

    private (string Grupo, string Nome, CheckFn Fn, string Afeta)[] Plan() => new (string, string, CheckFn, string)[]
    {
        ("Sistema", "Windows", Windows, "tudo"),
        ("Sistema", "Administrador", Admin, "ajustes de GPU e de CPU"),
        ("Sistema", "Programa", Runtime, "tudo"),
        ("Sistema", "Pasta de dados", Storage, "perfis e relatórios"),
        ("Sistema", "Fabricante", Maker, "módulos por marca"),
        ("Sistema", "Interface ASUS (ACPI)", AsusInterface, "módulo ASUS"),
        ("Sistema", "Sensores da ASUS", AsusSensors, "temperatura real da CPU, ventoinhas"),
        ("Sistema", "Modos da ASUS", AsusModesCheck, "modo da ASUS junto com o perfil"),
        ("Sistema", "Curvas de ventoinha (ASUS)", FanCurves, "perfil Manual"),
        ("Sistema", "Modo Eco da GPU (ASUS)", Eco, "desligar a placa dedicada no Economia"),
        ("Sistema", "Outros programas de ajuste", Conflicts, "trocas de perfil sem briga"),
        ("Processador", "Identificação", CpuName, "perfis de CPU"),
        ("Processador", "Contadores de uso e clock", Pdh, "Monitor"),
        ("Processador", "Planos de energia", PowerPlansCheck, "perfis de CPU"),
        ("Processador", "Carga de 8 s", CpuLoad, "validação da CPU"),
        ("Processador", "Sensor de temperatura", CpuTemp, "Monitor, relatório"),
        ("Processador", "Medidor de consumo", CpuPower, "Monitor, relatório"),
        ("Memória", "Leitura de RAM", Ram, "Monitor"),
        ("Placa de vídeo", "Driver NVIDIA (NVML)", NvmlCheck, "Monitor, otimização da GPU"),
        ("Placa de vídeo", "Ajuste de offset", Offsets, "otimização da GPU"),
        ("Placa de vídeo", "Limite de clock", ClockLock, "perfis Economia e Equilibrado"),
        ("Placa de vídeo", "Teste curto (CUDA)", Cuda, "otimização da GPU"),
        ("Placa de vídeo", "Log de quedas do driver", TdrLog, "detecção de instabilidade"),
        ("Interface", "Janela", () => (Check.Ok, "Janela nativa do Windows (WPF)."), "janela do programa"),
        ("Interface", "Bandeja", () => (Check.Ok, "Ícone perto do relógio funcionando."), "ícone na bandeja"),
        ("Interface", "Inicialização com o Windows", Startup, "aplicar perfil ao ligar"),
    };

    public static int Count => 26;

    /// <summary>Roda tudo, grava o relatório e capacidades.json. onCheck é chamado a cada verificação.</summary>
    public DiagnosticReport Run(Action<Check>? onCheck = null)
    {
        var started = DateTime.Now;
        string id = started.ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture);
        string folder = Path.Combine(Paths.DataDir, "relatorios", id);
        Directory.CreateDirectory(folder);
        var results = new List<Check>();
        using var log = new StreamWriter(Path.Combine(folder, "log.txt"), append: true, Encoding.UTF8);
        using var noEco = PowerThrottling.Off();
        Log.Info($"Diagnóstico iniciado ({Count} verificações)");
        foreach (var (grupo, nome, fn, afeta) in Plan())
        {
            var c = new Check { Grupo = grupo, Nome = nome, Afeta = afeta };
            CurrentName = nome;
            var sw = Stopwatch.StartNew();
            try
            {
                (c.Estado, c.Detalhe) = fn();
            }
            catch (Exception ex)            // uma verificação nunca derruba as outras
            {
                (c.Estado, c.Detalhe) = (Check.Falha, $"{ex.GetType().Name}: {ex.Message}");
            }
            c.Segundos = sw.Elapsed.TotalSeconds;
            c.NaoTestado = _notTested.Contains(nome);
            results.Add(c);
            log.WriteLine($"[{DateTime.Now:HH:mm:ss}] [{c.Estado.ToUpperInvariant(),5}] {grupo} / {nome}: {c.Detalhe}");
            log.Flush();
            onCheck?.Invoke(c);
        }

        var previous = LoadCapabilitiesFile();
        var caps = ComputeCapabilities(results, previous);
        var counts = new[] { Check.Ok, Check.Aviso, Check.Falha, Check.NA }
            .ToDictionary(s => s, s => results.Count(c => c.Estado == s));
        string result = counts[Check.Falha] > 0 ? "falhas" : counts[Check.Aviso] > 0 ? "avisos" : "ok";
        string message = $"{counts[Check.Ok]} ok, {counts[Check.Aviso]} avisos, {counts[Check.Falha]} falhas, " +
                         $"{counts[Check.NA]} não se aplicam.";
        string inicio = started.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

        var capsJson = new JsonObject();
        foreach (var (k, v) in caps) capsJson[k] = v;
        var countsJson = new JsonObject();
        foreach (var (k, v) in counts) countsJson[k] = v;
        var data = new JsonObject
        {
            ["id"] = id, ["tipo"] = "diagnostico", ["versao"] = _version, ["inicio"] = inicio,
            ["fim"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
            ["duracao_min"] = Math.Round((DateTime.Now - started).TotalMinutes, 1),
            ["resultado"] = result, ["mensagem"] = message, ["passos"] = new JsonArray(),
            ["verificacoes"] = new JsonArray(results.Select(c => (JsonNode)c.ToJson()).ToArray()),
            ["capacidades"] = capsJson, ["contagem"] = countsJson,
        };
        var report = new DiagnosticReport(folder, _version, inicio, result, message, results, caps);
        WriteAtomic(Path.Combine(folder, "relatorio.json"), data.ToJsonString(Config.JsonOptions));
        File.WriteAllText(report.TextFile, Text(report), Encoding.UTF8);

        var capsFile = new JsonObject { ["versao"] = _version, ["data"] = inicio };
        foreach (var (k, v) in caps) capsFile[k] = v;
        WriteAtomic(Paths.CapabilitiesFile, capsFile.ToJsonString(Config.JsonOptions));
        Log.Info($"Diagnóstico terminado: {message}");
        return report;
    }

    private readonly HashSet<string> _notTested = new();
    private string CurrentName { get; set; } = "";

    // -- verificações -------------------------------------------------------------
    private static string? Reg(string path, string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey(path);
        return key?.GetValue(name)?.ToString()?.Trim();
    }

    private (string, string) Windows()
    {
        const string nt = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        string build = Reg(nt, "CurrentBuild") ?? "?";
        string name = Reg(nt, "ProductName") ?? "Windows";
        if (int.TryParse(build, out int b) && b >= 22000)
            name = name.Replace("Windows 10", "Windows 11");   // o registro ainda diz "10" no 11
        string display = Reg(nt, "DisplayVersion") ?? "";
        return (Check.Ok, $"{name} {display}, compilação {build}".Replace("  ", " "));
    }

    private (string, string) Admin()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator)
            ? (Check.Ok, "Rodando como administrador.")
            : (Check.Falha, "Sem privilégio de administrador: ajustes de GPU e planos de energia não funcionam.");
    }

    private (string, string) Runtime() =>
        (Check.Ok, $"PerfilCerto {_version} (C#), .NET {Environment.Version}, {(Environment.Is64BitProcess ? "64" : "32")} bits");

    private (string, string) Storage()
    {
        string path = Path.Combine(Paths.DataDir, "teste_escrita.tmp");
        File.WriteAllText(path, "ok");
        File.Delete(path);
        return (Check.Ok, Paths.DataDir);
    }

    private (string, string) Maker()
    {
        const string bios = @"HARDWARE\DESCRIPTION\System\BIOS";
        string maker = Reg(bios, "SystemManufacturer") ?? "desconhecido";
        string model = Reg(bios, "SystemProductName") ?? "";
        string biosVer = Reg(bios, "BIOSVersion") ?? "";
        _vals["asus"] = maker.Contains("asus", StringComparison.OrdinalIgnoreCase);
        return (Check.Ok, $"{maker} {model}".Trim() + (biosVer != "" ? $", BIOS {biosVer}" : ""));
    }

    private bool IsAsus => _vals.TryGetValue("asus", out var v) && (bool)v;

    private (string, string) AsusInterface()
    {
        if (!IsAsus) return (Check.NA, "Notebook não é ASUS: funções da ASUS desligadas.");
        return _asus is null
            ? (Check.Aviso, "Interface ACPI da ASUS não encontrada (driver ASUS System Control Interface ausente?).")
            : (Check.Ok, "Interface ACPI da ASUS disponível.");
    }

    private (string, string) AsusSensors()
    {
        if (_asus is null) return (Check.NA, "Sem interface da ASUS.");
        int? cpu = _asus.CpuTemp(), gpu = _asus.GpuTemp();
        var (fc, fg) = _asus.FansRpm();
        if (cpu is null) return (Check.Aviso, "A BIOS não informou a temperatura da CPU.");
        _vals["asus_temp"] = true;
        var fans = new List<string>();
        if (fc is int a) fans.Add($"CPU {a} RPM");
        if (fg is int g) fans.Add($"GPU {g} RPM");
        return (Check.Ok, $"CPU {cpu} °C" + (gpu is int t ? $", GPU {t} °C" : "") +
                          (fans.Count > 0 ? "; ventoinhas: " + string.Join(", ", fans) : ""));
    }

    private (string, string) AsusModesCheck()
    {
        if (_asus is null) return (Check.NA, "Sem interface da ASUS.");
        return _asus.ModeSupported()
            ? (Check.Ok, "Modos Silencioso, Equilibrado e Turbo disponíveis (trocados junto com os perfis).")
            : (Check.Aviso, "A BIOS não informa o modo de desempenho: os perfis não trocam o modo da ASUS.");
    }

    private (string, string) FanCurves()
    {
        if (_asus is null) return (Check.NA, "Sem interface da ASUS.");
        var cfg = Config.Load();
        var saved = cfg.FactoryCurves;
        if (saved is not null && saved.Count == 3)
        {
            var silent = Fans.FloorFor(saved, "cpu");
            string s = silent is null ? "" : $" Silencioso da CPU: {silent[^2][1]}% em {silent[^2][0]} °C, 100% em {silent[^1][0]} °C.";
            return (Check.Ok, "Curvas de fábrica dos três modos guardadas: são o piso do perfil Manual." + s);
        }
        if (cfg.GetBool("curva_ventoinha_aplicada"))
            return (Check.Aviso, "Uma curva do Manual está gravada: as de fábrica só podem ser lidas depois de trocar de perfil.");
        var raw = _asus.FanCurveRaw("cpu", AsusModes.Balanced);
        return AsusAcpi.DecodeFanCurve(raw) is null
            ? (Check.Aviso, $"A BIOS devolveu uma curva que o programa não entende ({Convert.ToHexString(raw)}): o Manual não mexe nas ventoinhas.")
            : (Check.Ok, "A BIOS informa as curvas de ventoinha; elas serão guardadas na próxima troca de perfil.");
    }

    private (string, string) Eco()
    {
        if (_asus is null) return (Check.NA, "Sem interface da ASUS.");
        var (ok, why) = GpuEco.Supported(_asus);
        if (!ok) return (why.Contains("não tem") ? Check.NA : Check.Aviso, why);
        string state = GpuEco.IsOn(_asus) ? "desligada agora (Eco)" : "ligada agora";
        return (Check.Ok, $"Modo Eco disponível; placa dedicada {state}.");
    }

    private (string, string) Conflicts()
    {
        var apps = Apps.ConflictingRunning();
        return apps.Count > 0
            ? (Check.Aviso, $"{string.Join(" e ", apps)} aberto: ele também troca o modo da ASUS e os ajustes da GPU. " +
                            "Feche-o enquanto usa o PerfilCerto.")
            : (Check.Ok, "Nenhum outro programa de ajuste (G-Helper, Armoury Crate, Afterburner, ThrottleStop) aberto.");
    }

    private (string, string) CpuName()
    {
        string name = Reg(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString") ?? "?";
        return name.Contains("intel", StringComparison.OrdinalIgnoreCase)
            ? (Check.Ok, $"{name}, {Environment.ProcessorCount} núcleos lógicos")
            : (Check.Aviso, $"{name}: o PerfilCerto foi feito primeiro para Intel; os perfis de CPU podem funcionar em parte.");
    }

    private (string, string) Pdh()
    {
        using var cpu = new CpuSensors();
        Thread.Sleep(1000);
        var (util, mhz, _) = cpu.Sample();
        return util is null
            ? (Check.Falha, "Contadores de desempenho do Windows não responderam.")
            : (Check.Ok, $"Uso {util:0}%, clock {(mhz?.ToString() ?? "?")} MHz");
    }

    private (string, string) PowerPlansCheck()
    {
        var active = PowerPlans.Active();
        if (active is null) return (Check.Falha, "O Windows não informou o plano de energia ativo: perfis de CPU indisponíveis.");
        var settings = new (Guid Id, string Key, string Name)[]
        {
            (PowerPlans.BoostMode, "boost", "modo de turbo"), (PowerPlans.MaxState, "max", "estado máximo"),
            (PowerPlans.Epp, "epp", "preferência de energia"), (PowerPlans.Epp1, "epp1", "preferência dos núcleos E"),
            (PowerPlans.Sched, "sched", "agendamento híbrido"), (PowerPlans.SchedShort, "sched_short", "agendamento de threads curtas"),
        };
        var missing = settings.Where(s => PowerPlans.ReadProcessor(active.Value, s.Id) is null).ToList();
        if (missing.Any(m => m.Key == "boost"))
            return (Check.Falha, "O Windows não oferece o modo de turbo: perfis de CPU indisponíveis.");
        return missing.Count > 0
            ? (Check.Aviso, "Indisponíveis neste PC: " + string.Join(", ", missing.Select(m => m.Name)) + ".")
            : (Check.Ok, "Turbo, preferência de energia e agendamento híbrido disponíveis.");
    }

    /// <summary>Conta conhecida: o mesmo resultado sempre. Um núcleo instável erra a conta.</summary>
    public static ulong Work(ulong seed, int rounds)
    {
        ulong x = seed * 0x9E3779B97F4A7C15UL + 1;
        for (int i = 0; i < rounds; i++)
        {
            x ^= x << 13; x ^= x >> 7; x ^= x << 17;
            x = x * 0xD6E8FEB86659FD93UL + (ulong)i;
        }
        return x;
    }

    private (string, string) CpuLoad()
    {
        const int rounds = 2_000_000;
        int workers = Environment.ProcessorCount;
        var expected = Enumerable.Range(0, workers).Select(i => Work((ulong)i + 1, rounds)).ToArray();
        int? t0 = _asus?.CpuTemp();
        int errors = 0, done = 0;
        var until = DateTime.UtcNow.AddSeconds(8);
        var threads = Enumerable.Range(0, workers).Select(i => new Thread(() =>
        {
            while (DateTime.UtcNow < until)
            {
                if (Work((ulong)i + 1, rounds) != expected[i]) Interlocked.Increment(ref errors);
                Interlocked.Increment(ref done);
            }
        }) { IsBackground = true, Name = $"carga-{i}" }).ToList();
        using var cpu = new CpuSensors();
        var watts = new List<double>();
        int peak = 0;
        threads.ForEach(t => t.Start());
        while (DateTime.UtcNow < until)
        {
            Thread.Sleep(1000);
            var (_, mhz, w) = cpu.Sample();
            if (mhz is int m) peak = Math.Max(peak, m);
            if (w is double ww && ww > 0) watts.Add(ww);
        }
        threads.ForEach(t => t.Join(5000));
        int? t1 = _asus?.CpuTemp();
        _vals["cpu_power"] = watts.Count > 0;
        _vals["cpu_watts"] = watts.Count > 0 ? watts.Max() : 0.0;
        var parts = new List<string>
        {
            errors == 0 ? $"{workers} núcleos sem erros ({done} rodadas)" : $"ERROS DE CÁLCULO na CPU: {errors} de {done} rodadas",
        };
        if (peak > 0) parts.Add($"clock máximo {peak} MHz (base {cpu.BaseMhz})");
        if (watts.Count > 0) parts.Add($"até {watts.Max():0} W");
        if (t0 is int a && t1 is int b) parts.Add($"{a} → {b} °C");
        return (errors == 0 ? Check.Ok : Check.Falha, string.Join("; ", parts));
    }

    private (string, string) CpuTemp() =>
        _vals.ContainsKey("asus_temp")
            ? (Check.Ok, "Temperatura lida da BIOS da ASUS.")
            : (Check.Aviso, "Sem sensor de temperatura confiável: a temperatura da CPU fica como '—'.");

    private (string, string) CpuPower() =>
        _vals.TryGetValue("cpu_power", out var p) && (bool)p
            ? (Check.Ok, "Medidor de energia do Windows disponível: consumo da CPU no Monitor.")
            : (Check.Aviso, "Este notebook não expõe o medidor de energia do Windows: consumo da CPU indisponível.");

    private (string, string) Ram()
    {
        var r = CpuSensors.Ram();
        return r is (int used, int total)
            ? (Check.Ok, $"{used / 1024.0:0.0} de {total / 1024.0:0.0} GB em uso")
            : (Check.Falha, "O Windows não informou a memória.");
    }

    private (string, string) GpuSkipped(string nome)
    {
        _notTested.Add(nome);
        return _gpu.Parked
            ? (Check.NA, "Placa dedicada desligada (modo Eco): não testado agora. Troque para Equilibrado ou Desempenho e rode de novo.")
            : (Check.NA, "A placa NVIDIA não respondeu: não testado agora (as funções da GPU continuam como no diagnóstico anterior).");
    }

    /// <summary>A placa dedicada está ligada (a ASUS diz que o Eco está desligado), mas a NVML não abriu.</summary>
    private bool GpuMissingButOn()
    {
        if (_asus is null) return false;
        try { return GpuEco.Supported(_asus).Ok && !GpuEco.IsOn(_asus); }
        catch (Exception) { return false; }
    }

    private (string, string) NvmlCheck()
    {
        if (_gpu.Parked) return GpuSkipped("Driver NVIDIA (NVML)");
        _nvml = _gpu.Get();
        if (_nvml is null && GpuMissingButOn())
        {
            _notTested.Add("Driver NVIDIA (NVML)");
            return (Check.Aviso, $"A placa dedicada está ligada, mas o driver da NVIDIA não respondeu ({Nvml.LastOpenError}). " +
                                 "As funções da GPU continuam como no diagnóstico anterior. Se continuar assim, reinicie o notebook.");
        }
        if (_nvml is null) return (Check.NA, "Sem GPU NVIDIA ou driver não instalado.");
        string drv = _nvml.DriverVersion();
        string detail = $"{_nvml.Name()}, driver {drv}; {_nvml.Temperature()} °C, {_nvml.PowerW():0} W, {_nvml.ClockMhz()} MHz";
        bool old = int.TryParse(drv.Split('.')[0], out int major) && major < 555;
        return old ? (Check.Aviso, detail + ". Driver anterior ao 555: ajuste de clock indisponível.") : (Check.Ok, detail);
    }

    private (string, string) Offsets()
    {
        if (_gpu.Parked) return GpuSkipped("Ajuste de offset");
        if (_nvml is null) return _notTested.Contains("Driver NVIDIA (NVML)") ? GpuSkipped(CurrentName) : (Check.NA, "Sem GPU NVIDIA.");
        try
        {
            var core = _nvml.GetOffset(Nvml.ClockGraphics);
            var mem = _nvml.GetOffset(Nvml.ClockMem);
            _nvml.SetOffset(Nvml.ClockGraphics, core.Current);   // regrava o MESMO valor: não muda nada
            _nvml.SetOffset(Nvml.ClockMem, mem.Current);
            if (core.Max <= 0) return (Check.Falha, "O driver informa faixa de offset zero para esta GPU.");
            return (Check.Ok, $"Núcleo: atual +{core.Current}, faixa {core.Min} a +{core.Max} MHz; " +
                              $"memória: atual +{mem.Current}, faixa {mem.Min} a +{mem.Max} MHz");
        }
        catch (NvmlException ex) when (ex.NotSupported)
        {
            return (Check.Falha, "O driver não permite ajustar o offset de clock desta GPU.");
        }
        catch (NvmlException ex) when (ex.Transient)
        {
            return (Check.Aviso, $"O driver respondeu 'erro desconhecido' ({ex.Code}) depois de várias tentativas. " +
                                 "Costuma passar sozinho: use a placa por alguns segundos e rode o diagnóstico de novo.");
        }
    }

    private (string, string) ClockLock()
    {
        if (_gpu.Parked) return GpuSkipped("Limite de clock");
        if (_nvml is null) return _notTested.Contains("Driver NVIDIA (NVML)") ? GpuSkipped(CurrentName) : (Check.NA, "Sem GPU NVIDIA.");
        int max = _nvml.MaxClockMhz() ?? 0;
        var cfg = Config.Load();
        var active = cfg.ActiveProfile is string a ? ProfileService.Resolve(a, cfg) : null;
        try
        {
            _nvml.LockMaxClock(max);                       // no máximo: na prática não muda nada
        }
        catch (NvmlException ex)
        {
            return (ex.NotSupported ? Check.Aviso : Check.Falha,
                    "A GPU não aceita limitar o clock: Economia e Equilibrado usam limites por regra.");
        }
        finally
        {
            try
            {
                if (active is { GpuClockCapMhz: > 0 }) _nvml.LockMaxClock(active.GpuClockCapMhz);   // volta o do perfil ativo
                else _nvml.ResetLockedClock();
            }
            catch (NvmlException) { }
        }
        return (Check.Ok, $"Limite de clock aceito (máximo do driver: {max} MHz).");
    }

    private (string, string) Cuda()
    {
        if (_gpu.Parked) return GpuSkipped("Teste curto (CUDA)");
        if (_nvml is null) return _notTested.Contains("Driver NVIDIA (NVML)") ? GpuSkipped(CurrentName) : (Check.NA, "Sem GPU NVIDIA.");
        using var stress = new GpuStress();
        stress.Calibrate();
        stress.MakeReference();
        int stop = Limits.EffectiveGpuTempStop(_nvml.SlowdownTemperature());
        var r = stress.Run(4, () => (_nvml.Temperature() ?? 0, _nvml.PowerW() ?? 0, _nvml.ClockMhz() ?? 0), stop);
        if (!r.Ok) return (Check.Falha, $"Teste curto da GPU falhou ({r.Reason}): " + string.Join("; ", r.Details));
        return (Check.Ok, $"Kernels compilados e conferidos; {r.AluRuns} rodadas de cálculo, " +
                          $"memória {stress.MemElems * 4L / (1024 * 1024)} MB sem erros, banda {r.BandwidthGbps ?? 0:0} GB/s");
    }

    /// <summary>Quedas do driver de vídeo (evento 4101 do Display) nos últimos ms; null = log ilegível.</summary>
    public static int? CountDisplayResets(long ms)
    {
        string q = $"*[System[Provider[@Name='Display'] and (EventID=4101) and TimeCreated[timediff(@SystemTime) <= {ms}]]]";
        var (code, output) = RunHidden("wevtutil", $"qe System \"/q:{q}\" /f:xml /c:100");
        return code != 0 ? null : CountOccurrences(output, "<Event ");
    }

    private (string, string) TdrLog()
    {
        if (CountDisplayResets(7L * 24 * 3600 * 1000) is not int n)
            return (Check.Aviso, "Não foi possível ler o log de eventos do Windows.");
        string msg = $"Log de eventos legível; {n} queda(s) do driver de vídeo nos últimos 7 dias.";
        return n > 0 ? (Check.Aviso, msg + " Quedas sem teste em andamento podem indicar instabilidade.") : (Check.Ok, msg);
    }

    private (string, string) Startup()
    {
        string? cmd = Hardware.Startup.Command();
        if (cmd is null)
            return (Check.Ok, "Inicialização com o Windows desligada (dá para ligar na aba Sobre).");
        string? self = Environment.ProcessPath;
        if (self is null || !Hardware.Startup.PointsTo(cmd, self))
            return (Check.Aviso, $"Ao entrar no Windows abre outra versão ({cmd}). Para abrir esta, use a aba Sobre.");
        return Hardware.Startup.HasBatteryOrTimeLimit()
            ? (Check.Aviso, "A tarefa de inicialização foi criada com os padrões do Windows: não abre na bateria e fecha o programa " +
                            "depois de 3 dias. Desligue e ligue de novo na aba Sobre para corrigir.")
            : (Check.Ok, "Ao entrar no Windows, abre esta versão na bandeja (também na bateria).");
    }

    // -- capacidades ---------------------------------------------------------------
    private static readonly (string Key, string[] Ok, string[] Usable)[] CapabilityRules =
    {
        ("otimizacao_gpu", new[] { "Administrador", "Driver NVIDIA (NVML)", "Teste curto (CUDA)" }, new[] { "Ajuste de offset" }),
        ("limite_clock_gpu", new[] { "Administrador", "Limite de clock" }, Array.Empty<string>()),
        ("perfis_cpu", Array.Empty<string>(), new[] { "Administrador", "Planos de energia" }),
        ("monitor_gpu", Array.Empty<string>(), new[] { "Driver NVIDIA (NVML)" }),
        ("monitor_cpu", new[] { "Contadores de uso e clock" }, Array.Empty<string>()),
        ("temperatura_cpu", new[] { "Sensor de temperatura" }, Array.Empty<string>()),
        ("consumo_cpu", new[] { "Medidor de consumo" }, Array.Empty<string>()),
        ("bandeja", new[] { "Bandeja" }, Array.Empty<string>()),
        ("inicializacao", Array.Empty<string>(), new[] { "Inicialização com o Windows" }),
        ("asus_acpi", new[] { "Interface ASUS (ACPI)" }, Array.Empty<string>()),
        ("asus_modos", new[] { "Modos da ASUS" }, Array.Empty<string>()),
        ("asus_eco_gpu", new[] { "Modo Eco da GPU (ASUS)" }, Array.Empty<string>()),
    };

    /// <summary>Traduz o resultado em funções liberadas. Uma função que depende de algo
    /// não testado agora mantém o valor do diagnóstico anterior; sem diagnóstico anterior,
    /// o não testado conta como liberado (como no programa sem diagnóstico: tudo é tentado).</summary>
    public static Dictionary<string, bool> ComputeCapabilities(List<Check> checks, JsonObject? previous)
    {
        var st = new Dictionary<string, Check>();
        foreach (var c in checks) st[c.Nome] = c;
        bool Untested(string n) => st.TryGetValue(n, out var c) && c.NaoTestado;
        bool Is(string n, params string[] states) => st.TryGetValue(n, out var c) && (c.NaoTestado || states.Contains(c.Estado));
        var result = new Dictionary<string, bool>();
        foreach (var (key, ok, usable) in CapabilityRules)
        {
            bool? old = null;
            try { old = previous?[key]?.GetValue<bool>(); } catch (InvalidOperationException) { }
            if (ok.Concat(usable).Any(Untested) && old is bool keep)
                result[key] = keep;
            else
                result[key] = ok.All(n => Is(n, Check.Ok)) && usable.All(n => Is(n, Check.Ok, Check.Aviso));
        }
        return result;
    }

    private static JsonObject? LoadCapabilitiesFile()
    {
        try
        {
            return File.Exists(Paths.CapabilitiesFile) ? JsonNode.Parse(File.ReadAllText(Paths.CapabilitiesFile)) as JsonObject : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException) { return null; }
    }

    // -- relatório -------------------------------------------------------------------
    public static string Text(DiagnosticReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Diagnóstico do PerfilCerto {r.Version} - {r.Started}");
        sb.AppendLine($"Resultado: {r.Result} ({r.Message})");
        sb.AppendLine();
        string? grupo = null;
        foreach (var c in r.Checks)
        {
            if (c.Grupo != grupo) { grupo = c.Grupo; sb.AppendLine(grupo); }
            sb.AppendLine($"  [{c.Estado.ToUpperInvariant(),5}] {c.Nome}: {c.Detalhe}");
        }
        if (r.Capabilities.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Funções liberadas neste PC:");
            foreach (var (k, v) in r.Capabilities) sb.AppendLine($"  {(v ? "sim" : "não")}  {k}");
        }
        return sb.ToString();
    }

    /// <summary>O diagnóstico mais recente (desta versão ou da Python).</summary>
    public static DiagnosticReport? LoadLast()
    {
        string root = Path.Combine(Paths.DataDir, "relatorios");
        if (!Directory.Exists(root)) return null;
        foreach (var dir in Directory.GetDirectories(root).OrderByDescending(d => Path.GetFileName(d), StringComparer.Ordinal))
        {
            try
            {
                string file = Path.Combine(dir, "relatorio.json");
                if (!File.Exists(file) || JsonNode.Parse(File.ReadAllText(file)) is not JsonObject d) continue;
                if ((string?)d["tipo"] != "diagnostico" || d["verificacoes"] is not JsonArray arr) continue;
                var caps = new Dictionary<string, bool>();
                if (d["capacidades"] is JsonObject co)
                    foreach (var (k, v) in co)
                        if (v is JsonValue jv && jv.TryGetValue(out bool b)) caps[k] = b;
                return new DiagnosticReport(dir, (string?)d["versao"] ?? "?", (string?)d["inicio"] ?? "",
                    (string?)d["resultado"] ?? "", (string?)d["mensagem"] ?? "",
                    arr.Where(n => n is not null).Select(n => Check.FromJson(n!)).ToList(), caps);
            }
            catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException) { }
        }
        return null;
    }

    // -- utilidades ------------------------------------------------------------------
    private static (int Code, string Output) RunHidden(string exe, string args)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using var p = Process.Start(psi)!;
        string output = p.StandardOutput.ReadToEnd();
        p.StandardError.ReadToEnd();
        if (!p.WaitForExit(15000)) { try { p.Kill(); } catch (Exception) { } return (-1, ""); }
        return (p.ExitCode, output);
    }

    private static int CountOccurrences(string text, string what)
    {
        int n = 0, i = 0;
        while ((i = text.IndexOf(what, i, StringComparison.Ordinal)) >= 0) { n++; i += what.Length; }
        return n;
    }

    private static void WriteAtomic(string path, string content)
    {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, content, new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }
}
