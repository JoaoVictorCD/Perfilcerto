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
    public const int CoreStepMhz = 15;
    public const int MemOffsetCapMhz = 1000;
    public const int MemStepMhz = 100;
    public const int MarginSteps = 2;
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

    public bool Interrupted => Data["testing"] is JsonObject;
    public bool InProgress => Data.Count > 0 && Data["result"] is null;

    public void Save()
    {
        string tmp = _path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(Data.ToJsonString(Config.JsonOptions));
            fs.Write(bytes);
            fs.Flush(flushToDisk: true);           // como o fsync da versão Python
        }
        File.Move(tmp, _path, overwrite: true);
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
/// O algoritmo de ajuste (port de tuner.py): baseline no clock de fábrica, sobe o núcleo
/// em passos até falhar, depois a memória, recua 2 passos de margem e confirma num teste
/// longo (se falhar, recua memória e núcleo alternadamente).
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

    private int Search(string phase, int step, int cap, OffsetRange rng, int fixedCore)
    {
        if (_cp.GetInt($"{phase}_done") is int done) return done;
        int lastGood = _cp.GetInt($"{phase}_last_good") ?? 0;
        int? crashAt = CrashedAt(phase);
        double? bestBand = _cp.GetDouble("best_band");
        int upper = Limits.ClampOffset(cap, rng.Minimum, rng.Maximum, cap);
        for (int value = lastGood + step; value <= upper; value += step)
        {
            if (crashAt is int c && value >= c)
            {
                _log($"Parando em +{lastGood}: +{c} travou o PC antes.");
                break;
            }
            var (core, mem) = phase == "core" ? (value, 0) : (fixedCore, value);
            _log($"Testando {(phase == "core" ? "núcleo" : "memória")} +{value} MHz...");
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
            if (!o.Ok)
            {
                _log($"  Reprovado ({o.Reason}).");
                break;
            }
            _log("  Aprovado.");
            lastGood = value;
            if (o.BandwidthGbps is double b2 && (bestBand is null || b2 > bestBand))
            {
                bestBand = b2;
                _cp.Data["best_band"] = b2;
            }
            _cp.Data[$"{phase}_last_good"] = lastGood;
            _cp.Save();
        }
        _cp.Data[$"{phase}_done"] = lastGood;
        _cp.Save();
        return lastGood;
    }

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
        int coreGood = Search("core", Limits.CoreStepMhz, Limits.CoreOffsetCapMhz, coreRng, 0);
        int coreFinal = Math.Max(0, coreGood - Limits.MarginSteps * Limits.CoreStepMhz);

        // 3. Memória
        int memGood = 0;
        if (Result.Status == "ok")
            memGood = Search("mem", Limits.MemStepMhz, Limits.MemOffsetCapMhz, memRng, coreFinal);
        int memFinal = Math.Max(0, memGood - Limits.MarginSteps * Limits.MemStepMhz);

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
                if (turn == "mem" && memFinal > 0) memFinal = Math.Max(0, memFinal - Limits.MemStepMhz);
                else if (coreFinal > 0) coreFinal = Math.Max(0, coreFinal - Limits.CoreStepMhz);
                else memFinal = Math.Max(0, memFinal - Limits.MemStepMhz);
                turn = turn == "mem" ? "core" : "mem";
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
