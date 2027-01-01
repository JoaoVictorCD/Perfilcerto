using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PerfilCerto.Core;

public readonly record struct OffsetRange(int Minimum, int Maximum);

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
        _cp.Begin(phase, core, mem);                  // grava ANTES: se travar, sabemos o que estava em teste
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
        string phase = (string?)t["fase"] ?? "";
        int core = (int?)t["core"] ?? 0, mem = (int?)t["mem"] ?? 0;
        _log($"O teste anterior não terminou: o PC travou ou o programa foi fechado em {Optimizer.PhaseName(phase)} " +
             $"(núcleo +{core}, memória +{mem}). Esse valor foi reprovado.");
        _cp.Data["testing"] = null;
        _cp.Reject(phase, core, mem);
    }

    private int? CrashedAt(string phase)
    {
        if (_cp.Data["crashed"] is not JsonArray arr) return null;
        var values = arr.OfType<JsonObject>().Where(c => (string?)c["fase"] == phase)
                        .Select(c => (int?)c[phase == "core" ? "core" : "mem"] ?? 0).ToList();
        return values.Count > 0 ? values.Min() : null;
    }

    /// <summary>
    /// Os valores finais abaixo de todos os que já travaram o PC ou falharam depois da busca: não dá para saber se foi o núcleo ou
    /// a memória, então os dois recuam.
    /// </summary>
    private void StepBelowCrashes(ref int core, ref int mem)
    {
        if (_cp.Data["crashed"] is not JsonArray arr) return;
        int firstCore = core, firstMem = mem;
        foreach (var c in arr.OfType<JsonObject>().Where(c => (string?)c["fase"] is "confirm" or "render3d" or "eficiencia" or "curva"))
        {
            if ((int?)c["core"] is int badCore && badCore > 0)
                while (core >= badCore) core = Math.Max(0, core - Limits.CoreFineMhz);
            if ((int?)c["mem"] is int badMem && badMem > 0)
                while (mem >= badMem) mem = Math.Max(0, mem - Limits.MemFineMhz);
        }
        if ((core, mem) != (firstCore, firstMem))
            _log($"Os valores finais já falharam antes: recuando para núcleo +{core}, memória +{mem}.");
    }

    /// <summary>Parou no meio: a placa volta ao padrão e nenhum valor é usado.</summary>
    private TuneResult Interrupted(string status)
    {
        _b.Apply(0, 0);
        Result.Status = status;
        Result.Message = StopMessage(status);
        return Result;
    }

    /// <summary>O que dizer quando a otimização para sem gravar perfis (Optimizer.SavesProfiles).</summary>
    public static string StopMessage(string status) => status switch
    {
        "temperatura" => "A placa de vídeo chegou ao limite de temperatura, e a otimização parou. Limpe as ventoinhas e deixe o notebook " +
                         "ventilado. Nenhum perfil foi alterado; na próxima otimização o teste continua de onde parou.",
        "sem-temperatura" => "A temperatura da placa de vídeo deixou de ser lida, e a otimização parou por segurança. Reinicie o notebook antes " +
                             "de tentar de novo. Nenhum perfil foi alterado; na próxima otimização o teste continua de onde parou.",
        "instavel" => "O ajuste encontrado falhou num dos testes finais, e a otimização parou. Nenhum perfil foi alterado; na próxima " +
                      "otimização o teste continua com valores menores.",
        "cpu-com-erros" => "O processador errou contas no teste final, e a otimização parou. Nenhum perfil foi alterado. Confira a temperatura " +
                           "e a limpeza; se repetir, procure a assistência.",
        _ => "A placa de vídeo falhou no teste mesmo sem nenhum ajuste. Nenhum perfil foi alterado. Verifique limpeza, temperatura e driver.",
    };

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
            if (o.Interrupted)
            {
                Result.Status = o.Reason;
                return (lastGood, failAt is not null);        // sem "done": a busca não terminou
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
            if (o.Interrupted) return Interrupted(o.Reason);
            if (!o.Ok) return Interrupted("instavel-de-fabrica");
            _cp.Data["baseline_ok"] = true;
            _cp.Data["best_band"] = o.BandwidthGbps;
            _cp.Save();
        }

        // 2. Núcleo
        var (coreGood, coreFailed) = Search("core", Limits.CoreCoarseMhz, Limits.CoreFineMhz, Limits.CoreOffsetCapMhz, coreRng, 0);
        if (Result.Status != "ok") return Interrupted(Result.Status);
        int coreFinal = WithMargin(coreGood, coreFailed, Limits.CoreFineMhz);

        // 3. Memória
        var (memGood, memFailed) = Search("mem", Limits.MemCoarseMhz, Limits.MemFineMhz, Limits.MemOffsetCapMhz, memRng, coreFinal);
        if (Result.Status != "ok") return Interrupted(Result.Status);
        int memFinal = WithMargin(memGood, memFailed, Limits.MemFineMhz);
        // Acima do ponto de maior banda, a memória já começa a corrigir erros (a banda para de subir
        // ou cai um pouco, ainda sem reprovar): mais MHz ali só aumenta o risco, sem ganho.
        if (memFinal > 0 && _cp.GetInt("best_band_mem") is int peak && peak < memFinal)
        {
            _log($"A banda da memória foi máxima em +{peak} MHz e não subiu acima disso: usando +{peak} em vez de +{memFinal}.");
            memFinal = peak;
        }

        // 4. Confirmação: se falhar, recua memória e núcleo alternadamente
        StepBelowCrashes(ref coreFinal, ref memFinal);
        if (coreFinal > 0 || memFinal > 0)
        {
            _log("Teste final de confirmação...");
            string turn = "mem";
            while (true)
            {
                var o = Test("confirm", coreFinal, memFinal, _confirmSeconds);
                if (o.Ok) break;
                if (o.Interrupted) return Interrupted(o.Reason);
                if (coreFinal == 0 && memFinal == 0) return Interrupted("instavel-de-fabrica");
                turn = StepDown(ref coreFinal, ref memFinal, turn);
                _log($"  Recuando para núcleo +{coreFinal}, memória +{memFinal}.");
            }
        }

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
