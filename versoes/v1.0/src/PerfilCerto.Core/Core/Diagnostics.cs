using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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

    /// <summary>Separa o que precisa de atenção (falhas antes dos avisos) do resto, que mantém a ordem original.</summary>
    public static (List<Check> Problems, List<Check> Others) Split(IReadOnlyList<Check> checks) =>
        (checks.Where(c => c.Estado == Falha).Concat(checks.Where(c => c.Estado == Aviso)).ToList(),
         checks.Where(c => c.Estado is not (Falha or Aviso)).ToList());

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
    public string TextFile => Reports.TextFile(Folder);
}

/// <summary>
/// Diagnóstico rápido: confere quais funções do PerfilCerto funcionam neste PC.
/// Leva uns 15 segundos e NÃO otimiza nada. As leituras só leem; as poucas escritas
/// regravam o valor que já estava em uso (offset da GPU) ou são desfeitas na hora
/// (limite de clock). O resultado vira capacidades.json e um relatório.
/// </summary>
public sealed partial class Diagnostics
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
        ("Processador", "Carga de 8 s", CpuLoadCheck, "validação da CPU"),
        ("Processador", "Sensor de temperatura", CpuTemp, "Monitor, relatório"),
        ("Processador", "Medidor de consumo", CpuPower, "Monitor, relatório"),
        ("Memória", "Leitura de RAM", Ram, "Monitor"),
        ("Placa de vídeo", "Driver NVIDIA (NVML)", NvmlCheck, "Monitor, otimização da GPU"),
        ("Placa de vídeo", "Ajuste de offset", Offsets, "otimização da GPU"),
        ("Placa de vídeo", "Limite de clock", ClockLock, "perfis Economia e Equilibrado"),
        ("Placa de vídeo", "Teste curto (CUDA)", Cuda, "otimização da GPU"),
        ("Placa de vídeo", "Teste 3D (Direct3D 11)", Render3DCheck, "pontuação 3D e confirmação da otimização"),
        ("Placa de vídeo", "Log de quedas do driver", TdrLog, "detecção de instabilidade"),
        ("Interface", "Janela", () => (Check.Ok, "Janela nativa do Windows (WPF)."), "janela do programa"),
        ("Interface", "Bandeja", () => (Check.Ok, "Ícone perto do relógio funcionando."), "ícone na bandeja"),
        ("Interface", "Inicialização com o Windows", Startup, "aplicar perfil ao ligar"),
    };

    public static int Count => 27;

    /// <summary>Roda tudo, grava o relatório e capacidades.json. onCheck é chamado a cada verificação.</summary>
    public DiagnosticReport Run(Action<Check>? onCheck = null)
    {
        var started = DateTime.Now;
        string id = Reports.Id(started);
        string folder = Reports.CreateFolder(started);
        var results = new List<Check>();
        using var log = new StreamWriter(Path.Combine(folder, Reports.LogName), append: true, Encoding.UTF8);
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
        string inicio = Reports.Stamp(started);

        var capsJson = new JsonObject();
        foreach (var (k, v) in caps) capsJson[k] = v;
        var countsJson = new JsonObject();
        foreach (var (k, v) in counts) countsJson[k] = v;
        var data = new JsonObject
        {
            ["id"] = id, ["tipo"] = "diagnostico", ["versao"] = _version, ["inicio"] = inicio,
            ["fim"] = Reports.Stamp(DateTime.Now),
            ["duracao_min"] = Math.Round((DateTime.Now - started).TotalMinutes, 1),
            ["resultado"] = result, ["mensagem"] = message, ["passos"] = new JsonArray(),
            ["verificacoes"] = new JsonArray(results.Select(c => (JsonNode)c.ToJson()).ToArray()),
            ["capacidades"] = capsJson, ["contagem"] = countsJson,
        };
        var report = new DiagnosticReport(folder, _version, inicio, result, message, results, caps);
        Reports.Write(folder, data, Text(report));

        var capsFile = new JsonObject { ["versao"] = _version, ["data"] = inicio };
        foreach (var (k, v) in caps) capsFile[k] = v;
        Files.WriteAtomic(Paths.CapabilitiesFile, capsFile.ToJsonString(Config.JsonOptions));
        Log.Info($"Diagnóstico terminado: {message}");
        return report;
    }

    private readonly HashSet<string> _notTested = new();
    private string CurrentName { get; set; } = "";

    // -- capacidades ---------------------------------------------------------------
    private static readonly (string Key, string[] Ok, string[] Usable)[] CapabilityRules =
    {
        ("otimizacao_gpu", new[] { "Administrador", "Driver NVIDIA (NVML)", "Teste curto (CUDA)" }, new[] { "Ajuste de offset" }),
        ("teste_3d", new[] { "Teste 3D (Direct3D 11)" }, Array.Empty<string>()),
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
        foreach (var (dir, d) in Reports.NewestFirst(t => t == "diagnostico"))
        {
            if (d["verificacoes"] is not JsonArray arr) continue;
            try
            {
                var caps = new Dictionary<string, bool>();
                if (d["capacidades"] is JsonObject co)
                    foreach (var (k, v) in co)
                        if (v is JsonValue jv && jv.TryGetValue(out bool b)) caps[k] = b;
                return new DiagnosticReport(dir, (string?)d["versao"] ?? "?", (string?)d["inicio"] ?? "",
                    (string?)d["resultado"] ?? "", (string?)d["mensagem"] ?? "",
                    arr.Where(n => n is not null).Select(n => Check.FromJson(n!)).ToList(), caps);
            }
            catch (InvalidOperationException) { }
        }
        return null;
    }

    // -- utilidades ------------------------------------------------------------------
    private static int CountOccurrences(string text, string what)
    {
        int n = 0, i = 0;
        while ((i = text.IndexOf(what, i, StringComparison.Ordinal)) >= 0) { n++; i += what.Length; }
        return n;
    }
}
