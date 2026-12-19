using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace PerfilCerto.Core;

/// <summary>
/// Limites de segurança: os mesmos números de safety.py da versão Python. O PerfilCerto
/// nunca aumenta voltagem, potência máxima ou limite de temperatura; só mexe no offset de
/// clock da GPU, dentro da faixa que o driver informa E destes tetos.
/// </summary>
public static class Limits
{
    public const int CoreOffsetCapMhz = 300;
    /// <summary>Passo largo do núcleo até a primeira falha; depois o passo cai pela metade até o fino.</summary>
    public const int CoreCoarseMhz = 30;
    /// <summary>Passo fino do núcleo: 15 MHz é o menor degrau de clock das placas NVIDIA.</summary>
    public const int CoreFineMhz = 15;
    public const int MemOffsetCapMhz = 1000;
    public const int MemCoarseMhz = 100;
    public const int MemFineMhz = 25;
    /// <summary>Margem, em passos finos, abaixo do maior valor aprovado quando a busca achou uma falha.</summary>
    public const int MarginSteps = 2;
    /// <summary>Margem, em passos finos, quando a busca parou no teto sem nenhuma falha.</summary>
    public const int CapMarginSteps = 1;
    public const int GpuTempStopC = 87;
    public const double MemBandwidthDropPct = 1.5;
    public static readonly double[] SweepFractions = { 1.0, 0.9, 0.8, 0.7, 0.6, 0.5, 0.4 };
    public const double SweepSeconds = 30;
    public const double BalancedMinPerf = 0.85;
    public const double EconomyGpuClockFraction = 0.5;

    /// <summary>Temperatura de parada da GPU: 87 °C ou o slowdown do fabricante menos 5 °C.</summary>
    public static int EffectiveGpuTempStop(int? slowdownC) =>
        slowdownC is int s && s > 0 ? Math.Min(GpuTempStopC, s - 5) : GpuTempStopC;

    /// <summary>Offset dentro da faixa do driver e do teto; nunca negativo (não faz underclock).</summary>
    public static int ClampOffset(int value, int driverMin, int driverMax, int cap) =>
        Math.Max(Math.Max(0, driverMin), Math.Min(value, Math.Min(driverMax, cap)));
}

/// <summary>Resultado de um teste de estresse (campos com os nomes da versão Python).</summary>
public sealed class Outcome
{
    [JsonPropertyName("ok")] public bool Ok { get; set; }
    [JsonPropertyName("reason")] public string Reason { get; set; } = "";
    [JsonPropertyName("bandwidth_gbps")] public double? BandwidthGbps { get; set; }
    [JsonPropertyName("max_gpu_temp")] public int MaxGpuTemp { get; set; }
    [JsonPropertyName("max_core_mhz")] public int MaxCoreMhz { get; set; }
    [JsonPropertyName("alu_rate")] public double AluRate { get; set; }
    [JsonPropertyName("avg_power_w")] public double AvgPowerW { get; set; }

    public Outcome() { }
    public Outcome(bool ok, string reason = "", double? band = null, int temp = 0)
    {
        Ok = ok; Reason = reason; BandwidthGbps = band; MaxGpuTemp = temp;
    }
}

/// <summary>Um passo testado: fase, offsets e o resultado.</summary>
public sealed class TuneStep
{
    [JsonPropertyName("fase")] public string Phase { get; set; } = "";
    [JsonPropertyName("core")] public int Core { get; set; }
    [JsonPropertyName("mem")] public int Mem { get; set; }
    [JsonPropertyName("ok")] public bool Ok { get; set; }
    [JsonPropertyName("reason")] public string Reason { get; set; } = "";
    [JsonPropertyName("bandwidth_gbps")] public double? BandwidthGbps { get; set; }
    [JsonPropertyName("max_gpu_temp")] public int MaxGpuTemp { get; set; }
    [JsonPropertyName("max_core_mhz")] public int MaxCoreMhz { get; set; }
    [JsonPropertyName("alu_rate")] public double AluRate { get; set; }
    [JsonPropertyName("avg_power_w")] public double AvgPowerW { get; set; }

    public static TuneStep From(string phase, int core, int mem, Outcome o) => new()
    {
        Phase = phase, Core = core, Mem = mem, Ok = o.Ok, Reason = o.Reason, BandwidthGbps = o.BandwidthGbps,
        MaxGpuTemp = o.MaxGpuTemp, MaxCoreMhz = o.MaxCoreMhz, AluRate = o.AluRate, AvgPowerW = o.AvgPowerW,
    };
}

public readonly record struct OffsetRange(int Minimum, int Maximum);

/// <summary>O hardware visto pelo algoritmo (real ou simulado nos testes).</summary>
public interface ITuneBackend
{
    (OffsetRange Core, OffsetRange Mem) Ranges();
    void Apply(int core, int mem);
    Outcome Stress(double seconds);
    void Recover();                         // depois de uma queda do driver
}

public sealed class TuneResult
{
    /// <summary>"ok", "instavel-de-fabrica", "temperatura", "sem-suporte" ou "cancelado".</summary>
    public string Status { get; set; } = "ok";
    public int CoreLimit { get; set; }
    public int MemLimit { get; set; }
    public int CoreFinal { get; set; }
    public int MemFinal { get; set; }
    public List<TuneStep> Steps { get; } = new();
    public string Message { get; set; } = "";
}

public sealed class TuneCancelled : Exception
{
    public TuneCancelled() : base("Otimização cancelada.") { }
}

/// <summary>
/// Progresso em JSON (checkpoint.json, o mesmo formato da versão Python). Gravado ANTES de
/// cada teste: se o PC travar, na próxima vez o passo em teste conta como reprovado.
/// </summary>
public sealed class Checkpoint
{
    private readonly string _path;
    public JsonObject Data { get; private set; } = new();

    public Checkpoint(string path)
    {
        _path = path;
        try
        {
            if (File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject o) Data = o;
        }
        catch (Exception ex) when (ex is IOException or JsonException) { Data = new JsonObject(); }
    }

    public static string DefaultPath => Path.Combine(Paths.DataDir, "checkpoint.json");

    public bool InProgress => Data.Count > 0 && Data["result"] is null;

    public void Save()
    {
        Files.WriteAtomic(_path, Data.ToJsonString(Config.JsonOptions), flush: true);   // sobrevive a um travamento
    }

    public void Clear()
    {
        Data = new JsonObject();
        try { File.Delete(_path); } catch (IOException) { }
    }

    public int? GetInt(string key) => Data[key] is JsonValue v && v.TryGetValue(out int i) ? i
                                    : Data[key] is JsonValue d && d.TryGetValue(out double x) ? (int)x : null;
    public double? GetDouble(string key) => Data[key] is JsonValue v && v.TryGetValue(out double d) ? d : null;
}

/// <summary>
/// O algoritmo de ajuste: baseline no clock de fábrica, sobe o núcleo em passos largos até a
/// primeira falha e então refina entre o último aprovado e o reprovado com passos que caem pela
/// metade até o passo fino (núcleo 30 → 15 MHz; memória 100 → 50 → 25 MHz). Depois faz o mesmo na
/// memória, deixa uma margem de 2 passos finos (1 se parou no teto sem falhar) e confirma num teste
/// longo (se falhar, recua memória e núcleo alternadamente, um passo fino por vez).
/// </summary>
public sealed class Tuner
{
    private readonly ITuneBackend _b;
    private readonly Checkpoint _cp;
    private readonly double _stepSeconds, _confirmSeconds;
    private readonly Action<string> _log;
    private readonly Action<string, TuneStep?, double> _onTest;     // (fase, passo gravado ou null, segundos)
    private readonly Func<bool> _shouldStop;
    public TuneResult Result { get; } = new();

    public Tuner(ITuneBackend backend, Checkpoint checkpoint, double stepSeconds = 60, double confirmSeconds = 300,
                 Action<string>? log = null, Action<string, TuneStep?, double>? onTest = null, Func<bool>? shouldStop = null)
    {
        _b = backend;
        _cp = checkpoint;
        _stepSeconds = stepSeconds;
        _confirmSeconds = confirmSeconds;
        _log = log ?? (_ => { });
        _onTest = onTest ?? ((_, _, _) => { });
        _shouldStop = shouldStop ?? (() => false);
    }

    private void Record(string phase, int core, int mem, Outcome o)
    {
        var step = TuneStep.From(phase, core, mem, o);
        Result.Steps.Add(step);
        if (_cp.Data["steps"] is not JsonArray arr) _cp.Data["steps"] = arr = new JsonArray();
        arr.Add(JsonSerializer.SerializeToNode(step));
        _onTest(phase, step, 0);
    }

    private Outcome Test(string phase, int core, int mem, double seconds)
    {
        if (_shouldStop()) throw new TuneCancelled();
        _cp.Data["testing"] = new JsonObject { ["fase"] = phase, ["core"] = core, ["mem"] = mem };
        _cp.Save();                                   // grava ANTES: se travar, sabemos o que estava em teste
        _onTest(phase, null, seconds);
        _b.Apply(core, mem);
        var o = _b.Stress(seconds);
        _cp.Data["testing"] = null;
        if (_shouldStop())
        {
            _cp.Save();                               // cancelado no meio: não conta nem como aprovado nem reprovado
            throw new TuneCancelled();
        }
        Record(phase, core, mem, o);
        _cp.Save();
        if (!o.Ok && o.Reason == "driver") _b.Recover();
        return o;
    }

    private void ResumeFailure()
    {
        if (_cp.Data["testing"] is not JsonObject t) return;
        _log($"O teste anterior travou o PC em {(string?)t["fase"]} (núcleo +{(int?)t["core"]}, memória +{(int?)t["mem"]}). " +
             "Esse valor foi reprovado.");
        if (_cp.Data["crashed"] is not JsonArray crashed) _cp.Data["crashed"] = crashed = new JsonArray();
        crashed.Add(t.DeepClone());
        _cp.Data["testing"] = null;
        _cp.Save();
    }

    private int? CrashedAt(string phase)
    {
        if (_cp.Data["crashed"] is not JsonArray arr) return null;
        var values = arr.OfType<JsonObject>().Where(c => (string?)c["fase"] == phase)
                        .Select(c => (int?)c[phase == "core" ? "core" : "mem"] ?? 0).ToList();
        return values.Count > 0 ? values.Min() : null;
    }

    /// <summary>
    /// Busca o maior offset aprovado. Sobe em passos largos; ao reprovar, testa o meio entre o último
    /// aprovado e o reprovado (arredondado ao passo fino), até os dois ficarem a um passo fino de
    /// distância. Retorna o maior aprovado e se uma falha foi achada (senão parou no teto).
    /// Tudo fica no checkpoint: se o PC travar, o valor em teste conta como reprovado e a busca segue.
    /// </summary>
    private (int Good, bool Failed) Search(string phase, int coarse, int fine, int cap, OffsetRange rng, int fixedCore)
    {
        if (_cp.GetInt($"{phase}_done") is int done) return (done, _cp.GetInt($"{phase}_fail_at") is not null);
        int lastGood = _cp.GetInt($"{phase}_last_good") ?? 0;
        int? failAt = _cp.GetInt($"{phase}_fail_at");
        if (CrashedAt(phase) is int crash && (failAt is null || crash < failAt))
        {
            failAt = crash;
            _log($"+{crash} travou o PC antes: refinando abaixo dele.");
        }
        int step = _cp.GetInt($"{phase}_step") ?? coarse;
        double? bestBand = _cp.GetDouble("best_band");
        int upper = Limits.ClampOffset(cap, rng.Minimum, rng.Maximum, cap);
        while (true)
        {
            int value;
            if (failAt is int f)
            {
                if (f - lastGood <= fine) break;                          // resolução fina alcançada
                step = Math.Max(fine, (f - lastGood) / 2 / fine * fine);
                value = lastGood + step;
            }
            else
            {
                value = lastGood + step;
                if (value > upper)
                {
                    if (step <= fine) break;                              // no teto
                    step = Math.Max(fine, step / 2 / fine * fine);        // chega mais perto do teto com passos menores
                    continue;
                }
            }
            var (core, mem) = phase == "core" ? (value, 0) : (fixedCore, value);
            _log($"Testando {(phase == "core" ? "núcleo" : "memória")} +{value} MHz" + (failAt is null ? "..." : $" (refinando, passo de {step} MHz)..."));
            var o = Test(phase, core, mem, _stepSeconds);
            if (o.Ok && phase == "mem" && o.BandwidthGbps is double band && bestBand is double best && best > 0)
            {
                double drop = (best - band) / best * 100;
                if (drop > Limits.MemBandwidthDropPct)
                {
                    o = new Outcome(false, "banda", band, o.MaxGpuTemp) { MaxCoreMhz = o.MaxCoreMhz };
                    _log($"  Banda caiu {drop:0.0}%: a memória está corrigindo erros.");
                    if (Result.Steps.Count > 0)                 // o passo já foi gravado como aprovado: corrige
                    {
                        Result.Steps[^1].Ok = false;
                        Result.Steps[^1].Reason = "banda";
                        if (_cp.Data["steps"] is JsonArray arr && arr.Count > 0 && arr[^1] is JsonObject last)
                        {
                            last["ok"] = false;
                            last["reason"] = "banda";
                        }
                    }
                }
            }
            if (o.Reason == "temperatura")
            {
                Result.Status = "temperatura";
                break;
            }
            if (o.Ok)
            {
                _log("  Aprovado.");
                lastGood = value;
                if (o.BandwidthGbps is double b2 && (bestBand is null || b2 > bestBand))
                {
                    bestBand = b2;
                    _cp.Data["best_band"] = b2;
                    if (phase == "mem") _cp.Data["best_band_mem"] = value;
                }
            }
            else
            {
                _log($"  Reprovado ({o.Reason})." + (value - lastGood > fine ? " Refinando com passos menores." : ""));
                failAt = value;
            }
            _cp.Data[$"{phase}_last_good"] = lastGood;
            _cp.Data[$"{phase}_fail_at"] = failAt;
            _cp.Data[$"{phase}_step"] = step;
            _cp.Save();
        }
        _cp.Data[$"{phase}_done"] = lastGood;
        _cp.Data[$"{phase}_fail_at"] = failAt;
        _cp.Save();
        return (lastGood, failAt is not null);
    }

    /// <summary>
    /// Um passo fino para trás depois de uma confirmação reprovada: o lado da vez (núcleo ou memória),
    /// ou o outro se o da vez já está em zero. Devolve o lado da próxima vez.
    /// </summary>
    public static string StepDown(ref int core, ref int mem, string turn)
    {
        bool takeCore = turn == "core" ? core > 0 : mem <= 0;
        if (takeCore) core = Math.Max(0, core - Limits.CoreFineMhz);
        else mem = Math.Max(0, mem - Limits.MemFineMhz);
        return turn == "core" ? "mem" : "core";
    }

    /// <summary>A margem: 2 passos finos abaixo do aprovado se houve falha; 1 se parou no teto.</summary>
    public static int WithMargin(int good, bool failed, int fine) =>
        Math.Max(0, good - (failed ? Limits.MarginSteps : Limits.CapMarginSteps) * fine);

    public TuneResult Run()
    {
        try
        {
            return RunInner();
        }
        catch (TuneCancelled)
        {
            _b.Apply(0, 0);
            Result.Status = "cancelado";
            Result.Message = "Teste cancelado. A GPU voltou ao padrão de fábrica; na próxima otimização o teste continua de onde parou.";
            return Result;
        }
    }

    private TuneResult RunInner()
    {
        ResumeFailure();
        var (coreRng, memRng) = _b.Ranges();
        if (coreRng.Maximum <= 0)
        {
            Result.Status = "sem-suporte";
            Result.Message = "O driver não permite ajustar o clock desta GPU.";
            return Result;
        }

        // 1. Baseline
        if (_cp.Data["baseline_ok"]?.GetValue<bool>() != true)
        {
            _log("Testando no clock de fábrica...");
            var o = Test("baseline", 0, 0, _stepSeconds);
            if (!o.Ok)
            {
                _b.Apply(0, 0);
                Result.Status = o.Reason == "temperatura" ? "temperatura" : "instavel-de-fabrica";
                Result.Message = "A GPU falhou no teste mesmo sem nenhum ajuste. Nada foi alterado. " +
                                 "Verifique limpeza, temperatura e driver.";
                return Result;
            }
            _cp.Data["baseline_ok"] = true;
            _cp.Data["best_band"] = o.BandwidthGbps;
            _cp.Save();
        }

        // 2. Núcleo
        var (coreGood, coreFailed) = Search("core", Limits.CoreCoarseMhz, Limits.CoreFineMhz, Limits.CoreOffsetCapMhz, coreRng, 0);
        int coreFinal = WithMargin(coreGood, coreFailed, Limits.CoreFineMhz);

        // 3. Memória
        int memGood = 0;
        bool memFailed = false;
        if (Result.Status == "ok")
            (memGood, memFailed) = Search("mem", Limits.MemCoarseMhz, Limits.MemFineMhz, Limits.MemOffsetCapMhz, memRng, coreFinal);
        int memFinal = WithMargin(memGood, memFailed, Limits.MemFineMhz);
        // Acima do ponto de maior banda, a memória já começa a corrigir erros (a banda para de subir
        // ou cai um pouco, ainda sem reprovar): mais MHz ali só aumenta o risco, sem ganho.
        if (memFinal > 0 && _cp.GetInt("best_band_mem") is int peak && peak < memFinal)
        {
            _log($"A banda da memória foi máxima em +{peak} MHz e não subiu acima disso: usando +{peak} em vez de +{memFinal}.");
            memFinal = peak;
        }

        // 4. Confirmação: se falhar, recua memória e núcleo alternadamente
        if (Result.Status == "ok" && (coreFinal > 0 || memFinal > 0))
        {
            _log("Teste final de confirmação...");
            string turn = "mem";
            while (true)
            {
                var o = Test("confirm", coreFinal, memFinal, _confirmSeconds);
                if (o.Ok) break;
                if (o.Reason == "temperatura")
                {
                    Result.Status = "temperatura";
                    break;
                }
                if (coreFinal == 0 && memFinal == 0) break;
                turn = StepDown(ref coreFinal, ref memFinal, turn);
                _log($"  Recuando para núcleo +{coreFinal}, memória +{memFinal}.");
            }
        }

        if (Result.Status == "temperatura")
            Result.Message = "A GPU chegou ao limite de temperatura. Os ajustes foram mantidos conservadores; limpe as ventoinhas.";

        _b.Apply(0, 0);
        Result.CoreLimit = coreGood;
        Result.MemLimit = memGood;
        Result.CoreFinal = coreFinal;
        Result.MemFinal = memFinal;
        _cp.Data["result"] = new JsonObject
        {
            ["status"] = Result.Status, ["core_limit"] = coreGood, ["mem_limit"] = memGood,
            ["core_final"] = coreFinal, ["mem_final"] = memFinal, ["steps"] = null, ["message"] = Result.Message,
        };
        _cp.Save();
        return Result;
    }
}
