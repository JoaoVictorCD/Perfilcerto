using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using PerfilCerto.Hardware;

namespace PerfilCerto.Core;

/// <summary>Resultado de um perfil na pontuação 3D (uma passada, ou a média da ida e da volta).</summary>
public sealed class BenchResult
{
    [JsonPropertyName("perfil")] public string Profile { get; set; } = "";
    [JsonPropertyName("fonte")] public string Source { get; set; } = "";
    [JsonPropertyName("rotulo")] public string Label { get; set; } = "";
    [JsonPropertyName("placa")] public string Adapter { get; set; } = "";
    [JsonPropertyName("pontos")] public int Score { get; set; }
    [JsonPropertyName("pontos_graficos")] public int GraphicsScore { get; set; }
    [JsonPropertyName("pontos_cpu")] public int CpuScore { get; set; }
    [JsonPropertyName("fps_gt1")] public double Gt1Fps { get; set; }
    [JsonPropertyName("fps_gt2")] public double Gt2Fps { get; set; }
    /// <summary>Os 1% quadros mais lentos, o pior dos dois testes gráficos.</summary>
    [JsonPropertyName("fps_1pct")] public double LowFps { get; set; }
    [JsonPropertyName("gpu_w")] public double? GpuW { get; set; }
    [JsonPropertyName("cpu_w")] public double? CpuW { get; set; }
    [JsonPropertyName("gpu_temp")] public int? GpuTemp { get; set; }
    [JsonPropertyName("cpu_temp")] public int? CpuTemp { get; set; }
    [JsonPropertyName("gpu_mhz")] public int? GpuMhz { get; set; }
    [JsonPropertyName("gpu_uso")] public int? GpuUtil { get; set; }
    [JsonPropertyName("cpu_teste_w")] public double? CpuTestW { get; set; }
    [JsonPropertyName("passadas")] public int Passes { get; set; } = 1;
    /// <summary>Diferença entre a ida e a volta, em % dos pontos (null com uma passada só).</summary>
    [JsonPropertyName("margem_pct")] public double? MarginPct { get; set; }
    /// <summary>Tarefa leve (60 FPS travados a 1280x720 + uma conta curta da CPU a cada meio segundo): consumo total.</summary>
    [JsonPropertyName("leve_w")] public double? LightW { get; set; }
    /// <summary>% dos quadros da tarefa leve prontos dentro de 1/60 s.</summary>
    [JsonPropertyName("leve_no_tempo_pct")] public double? LightOnTimePct { get; set; }
    /// <summary>Tempo de resposta: quanto a CPU leva para uma conta curta (mediana), em ms. Menor é melhor.</summary>
    [JsonPropertyName("resposta_ms")] public double? ResponseMs { get; set; }
    /// <summary>Temperaturas no começo da medição, depois da espera para esfriar.</summary>
    [JsonPropertyName("inicio_gpu_c")] public int? StartGpuC { get; set; }
    [JsonPropertyName("inicio_cpu_c")] public int? StartCpuC { get; set; }
    /// <summary>A temperatura em que o teste para (limite de desaceleração da NVIDIA menos 2 °C).</summary>
    [JsonPropertyName("gpu_parada_c")] public int? GpuStopC { get; set; }
    [JsonPropertyName("ok")] public bool Ok { get; set; }
    /// <summary>Por que falhou; num perfil que deu certo, um aviso (por exemplo, uma passada parada pelo calor).</summary>
    [JsonPropertyName("motivo")] public string Reason { get; set; } = "";
    [JsonPropertyName("parada_por_temperatura")] public bool HeatStop { get; set; }
    [JsonPropertyName("monitoramento")] public List<Render3DSecond> Monitor { get; set; } = new();

    /// <summary>CPU + placa de vídeo nos testes gráficos (na integrada, o consumo dela já está no da CPU).</summary>
    [JsonIgnore] public double? TotalW => CpuW is null && GpuW is null ? null : (CpuW ?? 0) + (GpuW ?? 0);
    /// <summary>Pontos gráficos por watt: a eficiência.</summary>
    [JsonIgnore] public double? PointsPerWatt => TotalW is double w && w > 0 ? Math.Round(GraphicsScore / w, 1) : null;
}

/// <summary>
/// Durações de cada fase, em segundos. Settle: espera fixa depois da troca (modo da ASUS, ventoinhas
/// e placa assentarem); CoolMax: o máximo de espera para esfriar antes de medir.
/// </summary>
public sealed record BenchTimes(double Light, double Warmup, double Graphics, double Cpu, int Passes, double Settle, double CoolMax)
{
    public static readonly BenchTimes Fast = new(12, 8, 12, 8, 1, 10, 60);
    public static readonly BenchTimes Full = new(15, 12, 20, 10, 2, 10, 120);
    /// <summary>Segundos por perfil (estimativa): troca, espera, metade do máximo para esfriar e os testes.</summary>
    public double PerProfile => Passes * (3 + Settle + CoolMax / 2 + Light + Warmup + 2 * Graphics + Cpu);
}

/// <summary>Um loop do teste de estresse.</summary>
public sealed record StressLoop(
    [property: JsonPropertyName("loop")] int Number,
    [property: JsonPropertyName("pontos")] int Score,
    [property: JsonPropertyName("fps_gt1")] double Gt1Fps,
    [property: JsonPropertyName("fps_gt2")] double Gt2Fps,
    [property: JsonPropertyName("gpu_c")] int GpuTemp,
    [property: JsonPropertyName("gpu_w")] double GpuW,
    [property: JsonPropertyName("mhz")] int GpuMhz);

/// <summary>Resultado do teste de estresse.</summary>
public sealed class Stress3DResult
{
    public const double PassPct = 97;
    public string Label { get; set; } = "";
    public string Adapter { get; set; } = "";
    public int LoopsPlanned { get; set; }
    public List<StressLoop> Loops { get; } = new();
    public bool Ok { get; set; } = true;
    public string Reason { get; set; } = "";

    /// <summary>Pior loop / melhor loop, em %: a "estabilidade de quadros" do 3DMark.</summary>
    public double? StabilityPct => Loops.Count == 0 || Loops.Max(l => l.Score) <= 0 ? null
        : Math.Round(100.0 * Loops.Min(l => l.Score) / Loops.Max(l => l.Score), 1);

    public bool Passed => Ok && Loops.Count == LoopsPlanned && StabilityPct >= PassPct;
}

/// <summary>
/// Pontuação 3D no estilo do 3DMark (Time Spy): dois testes gráficos e um de CPU, depois de um
/// aquecimento que não conta. Os pontos gráficos são a média harmônica do FPS dos dois testes vezes
/// uma constante; a pontuação final é a média harmônica ponderada (85% gráficos, 15% CPU), que
/// premia subir o lado mais fraco. Os pontos são do PerfilCerto: não dá para comparar com os do 3DMark.
/// Quem troca os perfis é o aplicativo (App.RunBenchmark); aqui ficam a medição, a ordem e o relatório.
/// </summary>
public static class Benchmark3D
{
    public const int Format = 2;
    public const double GraphicsConstant = 40, CpuConstant = 1, GraphicsWeight = 0.85, CpuWeight = 0.15;
    public const int StressLoops = 20;
    public const double StressLoopSeconds = 15;
    /// <summary>Antes de cada medição, o notebook esfria até aqui (ou até o tempo máximo).</summary>
    public const int CoolGpuC = 60, CoolCpuC = 70;

    /// <summary>
    /// Onde a pontuação e o estresse param pelo calor. Os 87 °C da otimização servem para quando o
    /// PerfilCerto está procurando clock; aqui a placa roda em ajustes já aprovados, como num jogo, e
    /// 87 °C é só o alvo em que ela mesma segura o clock. O limite do fabricante é a temperatura de
    /// desaceleração que a NVIDIA informa: o teste para 2 °C antes dela (entre 87 e 95 °C).
    /// </summary>
    public static int GpuTempStop(int? slowdownC) =>
        slowdownC is int s && s > 0 ? Math.Clamp(s - 2, Limits.GpuTempStopC, 95) : Limits.GpuTempStopC;

    /// <summary>
    /// Espera o tempo fixo de assentar e depois o notebook esfriar (placa até 60 °C e CPU até 70 °C, no
    /// novo perfil, com as ventoinhas dele) ou o tempo máximo. Assim todos os perfis começam do mesmo
    /// ponto, e o anterior não esquenta o seguinte.
    /// </summary>
    public static async Task<(int? Gpu, int? Cpu)> CoolDown(AsusAcpi? asus, GpuHolder gpu, BenchTimes times,
                                                            Action<string> status, CancellationToken token)
    {
        for (int i = (int)times.Settle; i > 0; i--)
        {
            status($"esperando o perfil assentar ({i} s)");
            await Task.Delay(1000, token);
        }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            int? g = null, c = null;
            try { g = gpu.Get()?.Temperature() ?? asus?.GpuTemp(); } catch (Exception) { }
            try { c = asus?.CpuTemp(); } catch (Exception) { }
            bool cool = (g is null || g <= CoolGpuC) && (c is null || c <= CoolCpuC);
            double left = times.CoolMax - clock.Elapsed.TotalSeconds;
            if (cool || left <= 0) return (g, c);
            status($"esfriando antes de medir: GPU {g?.ToString() ?? "-"} °C, CPU {c?.ToString() ?? "-"} °C " +
                   $"(alvo {CoolGpuC}/{CoolCpuC} °C, no máximo mais {left:0} s)");
            await Task.Delay(1000, token);
        }
    }

    public static int GraphicsPoints(double gt1, double gt2) =>
        gt1 <= 0 || gt2 <= 0 ? 0 : (int)Math.Round(GraphicsConstant * 2 / (1 / gt1 + 1 / gt2));

    public static int CpuPoints(double mips) => mips <= 0 ? 0 : (int)Math.Round(CpuConstant * mips);

    public static int TotalPoints(int graphics, int cpu) =>
        graphics <= 0 || cpu <= 0 ? 0 : (int)Math.Round((GraphicsWeight + CpuWeight) / (GraphicsWeight / graphics + CpuWeight / cpu));

    /// <summary>
    /// A ordem dos perfis: cada perfil do PerfilCerto ao lado do de fábrica, alternando quem vai
    /// primeiro, para nenhum lado pegar sempre o notebook mais frio. Na segunda passada a ordem
    /// inteira se inverte.
    /// </summary>
    public static List<(string Source, string Profile)> Plan(IReadOnlyList<string> profiles, bool own, bool factory, int passes)
    {
        var one = new List<(string, string)>();
        for (int i = 0; i < profiles.Count; i++)
        {
            var pair = new List<(string, string)>();
            if (own) pair.Add((Config.SourcePerfilCerto, profiles[i]));
            if (factory) pair.Add((Config.SourceFactory, profiles[i]));
            if (i % 2 == 1) pair.Reverse();
            one.AddRange(pair);
        }
        var plan = new List<(string, string)>(one);
        for (int p = 1; p < passes; p++)
        {
            one.Reverse();
            plan.AddRange(one);
        }
        return plan;
    }

    /// <summary>Rodadas da conta curta da CPU no tempo de resposta (uns 10 ms num núcleo rápido).</summary>
    public const int ResponseRounds = 3_000_000;

    /// <summary>
    /// A tarefa leve, medida com o notebook ainda frio: 60 FPS travados a 1280x720 na placa integrada
    /// (onde o Windows desenha vídeo, navegador e interface; a dedicada, se ligada, fica parada e o
    /// consumo dela conta) e, ao mesmo tempo, uma conta curta da CPU a cada meio segundo (como um clique ou
    /// uma página abrindo), cujo tempo é o "tempo de resposta". Mede o consumo total fazendo isso.
    /// </summary>
    private static void Light(BenchResult result, AsusAcpi? asus, Nvml? nvml, double seconds, Func<bool> stop)
    {
        using var r3d = Render3D.TryOpen(out _, 1280, 720, integrated: true);
        if (r3d is null) return;
        var responses = new List<double>();
        var gpuW = new List<double>();
        using var done = new CancellationTokenSource();
        var cpuJob = Task.Run(() =>
        {
            ulong seed = 1;
            var sw = new System.Diagnostics.Stopwatch();
            while (!done.IsCancellationRequested)
            {
                sw.Restart();
                seed = CpuLoad.Work(seed, ResponseRounds) | 1;
                lock (responses) responses.Add(sw.Elapsed.TotalMilliseconds);
                done.Token.WaitHandle.WaitOne(500);
            }
        });
        var gpuReader = Task.Run(() =>
        {
            while (!done.IsCancellationRequested && nvml is not null)
            {
                if (nvml.PowerW() is double w && w > 0) lock (gpuW) gpuW.Add(w);
                done.Token.WaitHandle.WaitOne(1000);
            }
        });
        using var cpu = new CpuSampler(asus, 3000);
        var paced = r3d.RunPaced(Render3DScene.Leve, seconds, 60, stop);
        cpu.Stop();
        done.Cancel();
        Task.WaitAll(cpuJob, gpuReader);
        result.LightOnTimePct = paced.OnTimePct;
        double? g = gpuW.Count > 2 ? gpuW.Skip(2).Average() : null;
        result.LightW = cpu.AvgWatts is double c ? Math.Round(c + (g ?? 0), 1) : null;
        if (responses.Count > 4)
        {
            var sorted = responses.Skip(2).OrderBy(x => x).ToList();   // as duas primeiras: o clock ainda subindo
            result.ResponseMs = Math.Round(sorted[sorted.Count / 2], 1);
        }
    }

    /// <summary>Mede o perfil atual. Com a placa dedicada desligada (Eco), mede a integrada.</summary>
    public static BenchResult Measure(AsusAcpi? asus, GpuHolder gpu, BenchTimes times, Func<bool> stop, Action<string> phase,
                                      Action<byte[]>? preview)
    {
        var result = new BenchResult();
        using var noEco = PowerThrottling.Off();
        phase($"tarefa leve: 60 FPS e respostas da CPU ({times.Light:0} s)");
        try { Light(result, asus, Render3D.NvidiaPresent() ? gpu.Get() : null, times.Light, stop); }
        catch (Exception ex) when (ex is InvalidOperationException or SharpGen.Runtime.SharpGenException) { }
        if (stop()) return Fail(result, "cancelado");
        var r3d = Render3D.TryOpen(out string error);
        if (r3d is null)
        {
            result.Reason = error;
            return result;
        }
        try
        {
            var nvml = r3d.IsNvidia ? gpu.Get() : null;
            result.Adapter = r3d.AdapterName;
            r3d.MakeReference();                 // no clock deste perfil: quadros iguais entre si = estável
            int stopTemp = GpuTempStop(nvml?.SlowdownTemperature());
            if (nvml is not null) result.GpuStopC = stopTemp;
            Func<GpuReading> read = () => GpuReading.Read(nvml);

            phase($"aquecendo ({times.Warmup:0} s, não conta)");
            var warm = r3d.Run(Render3DScene.Geometria, times.Warmup, read, stopTemp, stop, preview);
            if (!warm.Ok) return Fail(result, warm);

            using var cpuG = new CpuSampler(asus, 1000);
            phase($"teste gráfico 1, geometria ({times.Graphics:0} s)");
            var gt1 = r3d.Run(Render3DScene.Geometria, times.Graphics, read, stopTemp, stop, preview);
            if (!gt1.Ok) return Fail(result, gt1);
            phase($"teste gráfico 2, sombreamento ({times.Graphics:0} s)");
            var gt2 = r3d.Run(Render3DScene.Sombreamento, times.Graphics, read, stopTemp, stop, preview);
            cpuG.Stop();
            if (!gt2.Ok) return Fail(result, gt2);
            if (stop()) return Fail(result, "cancelado");

            result.Gt1Fps = gt1.AvgFps;
            result.Gt2Fps = gt2.AvgFps;
            result.LowFps = Math.Min(gt1.LowFps, gt2.LowFps);
            result.GraphicsScore = GraphicsPoints(gt1.AvgFps, gt2.AvgFps);
            result.GpuW = nvml is null ? null : Math.Round((gt1.AvgGpuW + gt2.AvgGpuW) / 2, 1);
            result.GpuTemp = nvml is null ? null : Math.Max(gt1.MaxGpuTemp, gt2.MaxGpuTemp);
            result.GpuMhz = nvml is null ? null : (gt1.AvgCoreMhz + gt2.AvgCoreMhz) / 2;
            result.GpuUtil = nvml is null ? null : (gt1.AvgUtilPct + gt2.AvgUtilPct) / 2;
            result.CpuW = cpuG.AvgWatts;
            result.CpuTemp = cpuG.MaxTemp;
            result.Monitor.AddRange(gt1.Seconds.Concat(gt2.Seconds.Select(x => x with { Second = x.Second + times.Graphics })));
        }
        catch (Exception ex) when (ex is InvalidOperationException or SharpGen.Runtime.SharpGenException)
        {
            return Fail(result, ex.Message);
        }
        finally
        {
            r3d.Dispose();
        }

        phase($"teste de CPU ({times.Cpu:0} s)");
        using (var cpuC = new CpuSampler(asus, 2000))
        {
            var cpu = CpuLoad.Run(times.Cpu, stop: stop);
            cpuC.Stop();
            result.CpuTestW = cpuC.AvgWatts;
            if (cpu.RoundsBad > 0) return Fail(result, $"a CPU errou {cpu.RoundsBad} conta(s) no teste de CPU");
            result.CpuScore = CpuPoints(cpu.Mips);
        }
        result.Score = TotalPoints(result.GraphicsScore, result.CpuScore);
        result.Ok = result.Score > 0;
        if (!result.Ok) result.Reason = "sem quadros medidos";
        return result;
    }

    private static BenchResult Fail(BenchResult r, Render3DResult run)
    {
        r.HeatStop = run.Reason == "temperatura";
        return Fail(r, $"{(run.Scene == Render3DScene.Geometria ? "geometria" : "sombreamento")}: {run.Detail}");
    }

    private static BenchResult Fail(BenchResult r, string reason)
    {
        r.Ok = false;
        r.Reason = reason;
        return r;
    }

    /// <summary>
    /// Junta as passadas de um perfil: médias, e a diferença entre elas como margem de erro. Artefato
    /// ou driver numa passada derruba o perfil; uma passada parada só pelo calor fica de fora, com aviso.
    /// </summary>
    public static BenchResult Combine(IReadOnlyList<BenchResult> all)
    {
        if (all.Count == 1) return all[0];
        var bad = all.FirstOrDefault(r => !r.Ok && !r.HeatStop);
        if (bad is not null) return bad;
        var runs = all.Where(r => r.Ok).ToList();
        if (runs.Count == 0) return all[0];
        if (runs.Count == 1)
        {
            var hot = all.First(r => !r.Ok);
            runs[0].Reason = $"só uma passada valeu; a outra parou pelo calor ({hot.Reason})";
            return runs[0];
        }
        static double? AvgD(IEnumerable<double?> v) => v.All(x => x is null) ? null : Math.Round(v.Average(x => x ?? 0), 1);
        static int? AvgI(IEnumerable<int?> v) => v.All(x => x is null) ? null : (int)Math.Round(v.Average(x => x ?? 0));
        var f = runs[0];
        var c = new BenchResult
        {
            Profile = f.Profile, Source = f.Source, Label = f.Label, Adapter = f.Adapter, Ok = true, Passes = runs.Count,
            Gt1Fps = Math.Round(runs.Average(r => r.Gt1Fps), 1), Gt2Fps = Math.Round(runs.Average(r => r.Gt2Fps), 1),
            LowFps = runs.Min(r => r.LowFps), CpuScore = (int)Math.Round(runs.Average(r => r.CpuScore)),
            GpuW = AvgD(runs.Select(r => r.GpuW)), CpuW = AvgD(runs.Select(r => r.CpuW)), CpuTestW = AvgD(runs.Select(r => r.CpuTestW)),
            GpuTemp = runs.Max(r => r.GpuTemp), CpuTemp = runs.Max(r => r.CpuTemp),
            GpuMhz = AvgI(runs.Select(r => r.GpuMhz)), GpuUtil = AvgI(runs.Select(r => r.GpuUtil)), Monitor = f.Monitor,
            StartGpuC = runs.Max(r => r.StartGpuC), StartCpuC = runs.Max(r => r.StartCpuC), GpuStopC = f.GpuStopC,
            LightW = AvgD(runs.Select(r => r.LightW)), LightOnTimePct = AvgD(runs.Select(r => r.LightOnTimePct)),
            ResponseMs = AvgD(runs.Select(r => r.ResponseMs)),
        };
        c.GraphicsScore = GraphicsPoints(c.Gt1Fps, c.Gt2Fps);
        c.Score = TotalPoints(c.GraphicsScore, c.CpuScore);
        double mean = runs.Average(r => r.Score);
        c.MarginPct = mean > 0 ? Math.Round(100 * (runs.Max(r => r.Score) - runs.Min(r => r.Score)) / mean, 1) : null;
        return c;
    }

    /// <summary>
    /// O mais rápido e o mais eficiente. Quando o segundo colocado fica dentro da margem de erro
    /// (a diferença entre a ida e a volta, no mínimo 2%), é empate técnico.
    /// </summary>
    public static (BenchResult? Fastest, BenchResult? Efficient, bool Tie) Best(List<BenchResult> results)
    {
        var ok = results.Where(r => r.Ok && r.Score > 0).OrderByDescending(r => r.Score).ToList();
        var fastest = ok.FirstOrDefault();
        bool tie = false;
        if (ok.Count > 1)
        {
            double margin = Math.Max(2.0, Math.Max(ok[0].MarginPct ?? 0, ok[1].MarginPct ?? 0));
            tie = 100.0 * (ok[0].Score - ok[1].Score) / ok[0].Score < margin;
        }
        return (fastest, ok.Where(r => r.PointsPerWatt is not null).OrderByDescending(r => r.PointsPerWatt).FirstOrDefault(), tie);
    }

    public static string Summary(List<BenchResult> results)
    {
        var (fastest, efficient, tie) = Best(results);
        if (fastest is null) return "Nenhum perfil terminou a pontuação.";
        string s = $"Maior pontuação: {fastest.Label} ({fastest.Score} pontos)";
        if (tie)
        {
            var second = results.Where(r => r.Ok && r != fastest).OrderByDescending(r => r.Score).First();
            s += $", em empate técnico com {second.Label} ({second.Score})";
        }
        s += ".";
        if (efficient is not null) s += $" Mais eficiente: {efficient.Label} ({efficient.PointsPerWatt:0.0} pontos gráficos por watt).";
        int bad = results.Count(r => !r.Ok);
        if (bad > 0) s += $" {bad} perfil(is) com problema: veja a tabela.";
        return s;
    }

    private static string Res() => $"{Render3D.DefaultWidth}x{Render3D.DefaultHeight}";

    /// <summary>Grava o relatório (relatorios/AAAA-MM-DD_HHMMSS, tipo "pontuacao_3d").</summary>
    public static string Save(string version, DateTime started, bool fast, List<BenchResult> results)
    {
        var best = Best(results);
        var data = Header("pontuacao_3d", version, started);
        data["rapido"] = fast;
        data["passadas"] = fast ? BenchTimes.Fast.Passes : BenchTimes.Full.Passes;
        data["resultado"] = results.All(r => r.Ok) ? "ok" : "avisos";
        data["mensagem"] = Summary(results);
        data["melhor_pontuacao"] = best.Fastest?.Label;
        data["empate_tecnico"] = best.Tie;
        data["melhor_eficiencia"] = best.Efficient?.Label;
        var goals = ProfileGoals.Evaluate(results);
        data["notas_objetivo"] = new JsonArray(goals.Select(g => (JsonNode)new JsonObject
        {
            ["perfil"] = g.Result.Label, ["objetivo"] = g.Goal, ["nota"] = g.Grade, ["minimo_ok"] = g.Gate, ["minimo"] = g.GateText,
            ["veredito"] = g.Verdict,
            ["criterios"] = new JsonArray(g.Criteria.Select(c => (JsonNode)new JsonObject
            {
                ["nome"] = c.Name, ["peso"] = c.Weight, ["valor"] = Math.Round(c.Value, 3), ["medido"] = c.Detail,
            }).ToArray()),
        }).ToArray());
        data["resultados"] = JsonSerializer.SerializeToNode(results);
        return Write(data, started, Text(version, started, fast, results));
    }

    private static JsonObject Header(string type, string version, DateTime started) => new()
    {
        ["id"] = started.ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture), ["tipo"] = type, ["formato"] = Format,
        ["versao"] = version,
        ["inicio"] = started.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
        ["fim"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
        ["resolucao"] = Res(),
    };

    private static string Write(JsonObject data, DateTime started, string text)
    {
        string folder = Path.Combine(Paths.DataDir, "relatorios", started.ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(folder);
        Files.WriteAtomic(Path.Combine(folder, "relatorio.json"), data.ToJsonString(Config.JsonOptions));
        File.WriteAllText(Path.Combine(folder, "relatorio.txt"), text, Encoding.UTF8);
        return folder;
    }

    public static string Text(string version, DateTime started, bool fast, List<BenchResult> results)
    {
        var inv = CultureInfo.InvariantCulture;
        var t = fast ? BenchTimes.Fast : BenchTimes.Full;
        var sb = new StringBuilder();
        sb.AppendLine($"Pontuação 3D do PerfilCerto {version} - {started:yyyy-MM-dd HH:mm}");
        sb.AppendLine($"Cena própria em Direct3D 11, {Res()}, fora da tela, até 3 quadros na fila. Por perfil: tarefa leve de " +
                      $"{t.Light:0} s (60 FPS travados a 1280x720 na placa integrada + uma conta curta da CPU a cada 0,5 s), aquecimento de " +
                      $"{t.Warmup:0} s (não conta), teste gráfico 1 (geometria) e 2 (sombreamento) de {t.Graphics:0} s cada " +
                      $"(o 1º segundo não conta) e teste de CPU de {t.Cpu:0} s. Antes de cada medição: {t.Settle:0} s para o perfil " +
                      $"assentar e espera até GPU {CoolGpuC} °C e CPU {CoolCpuC} °C (no máximo {t.CoolMax:0} s).");
        sb.AppendLine(t.Passes > 1
            ? "Duas passadas, a segunda na ordem inversa; a margem é a diferença entre elas."
            : "Uma passada (rápida): sem margem de erro medida; diferenças abaixo de 2% são empate.");
        sb.AppendLine("Pontos: gráficos = 40 x média harmônica do FPS dos dois testes; CPU = milhões de contas por segundo; " +
                      "final = média harmônica ponderada (85% gráficos, 15% CPU). Não comparável com o 3DMark.");
        sb.AppendLine(Summary(results));
        sb.AppendLine();
        sb.AppendLine("  perfil                    pontos  gráf.   CPU   GT1 FPS  GT2 FPS  1% lentos  CPU+GPU  pts/W  GPU MHz  uso   GPU °C  início GPU/CPU  margem  resultado");
        foreach (var r in results)
        {
            string w = r.TotalW is double tw ? $"{tw.ToString("0.0", inv)} W" : "?";
            sb.AppendLine($"  {r.Label,-25} {r.Score,6} {r.GraphicsScore,6} {r.CpuScore,6} {r.Gt1Fps.ToString("0.0", inv),8} " +
                          $"{r.Gt2Fps.ToString("0.0", inv),8} {r.LowFps.ToString("0.0", inv),10} {w,8} " +
                          $"{(r.PointsPerWatt?.ToString("0.0", inv) ?? "-"),6} {(r.GpuMhz?.ToString() ?? "-"),8} " +
                          $"{(r.GpuUtil is int u ? u + "%" : "-"),5} {(r.GpuTemp?.ToString() ?? "-"),7} " +
                          $"{$"{r.StartGpuC?.ToString() ?? "-"}/{r.StartCpuC?.ToString() ?? "-"} °C",15} " +
                          $"{(r.MarginPct is double m ? m.ToString("0.0", inv) + "%" : "-"),7}  " +
                          $"{(r.Ok ? "ok" + (r.Reason.Length > 0 ? " (" + r.Reason + ")" : "") : "FALHOU: " + r.Reason)}");
        }
        sb.AppendLine();
        foreach (var r in results.Where(r => r.Adapter.Length > 0).GroupBy(r => r.Adapter))
            sb.AppendLine($"  Placa {r.Key}: {string.Join(", ", r.Select(x => x.Label))}");

        var goals = ProfileGoals.Evaluate(results);
        if (goals.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Notas por objetivo (0 a 100). Cada perfil é julgado pelo que promete; cada critério compara com o melhor");
            sb.AppendLine("valor da rodada (o melhor vale 100%). Sem o mínimo do objetivo, o perfil não atinge o objetivo.");
            sb.AppendLine("  Economia: mínimo = 60 FPS na tarefa leve (95% dos quadros no tempo) e resposta da CPU em até 33 ms (2 quadros a 60 Hz);");
            sb.AppendLine("            consumo na tarefa leve 60%, consumo em carga 20%, tempo de resposta 20%.");
            sb.AppendLine("  Equilibrado: mínimo = 85% da maior pontuação; eficiência 45%, pontuação 35%, consumo na tarefa leve 10%,");
            sb.AppendLine("            temperatura da placa 10%.");
            sb.AppendLine("  Desempenho: mínimo = nenhuma passada parada pelo calor; pontuação 65%, 1% mais lentos 20%, folga de temperatura 15%.");
            sb.AppendLine("  Nota: 85 ou mais = atingiu; 65 a 84 = parcial; abaixo de 65 = abaixo.");
            sb.AppendLine(ProfileGoals.Summary(goals));
            foreach (var g in goals)
            {
                sb.AppendLine($"  {g.Result.Label,-25} nota {g.Grade,3}  {g.Verdict,-11} mínimo: {g.GateText}");
                foreach (var c in g.Criteria)
                    sb.AppendLine($"      {c.Name,-30} peso {c.Weight * 100,3:0}%  {c.Value * 100,5:0}%  ({c.Detail})");
            }
        }
        return sb.ToString();
    }

    /// <summary>A pontuação mais recente (do formato atual), para mostrar ao abrir a aba.</summary>
    public static (string Folder, string When, bool Fast, List<BenchResult> Results)? LoadLast()
    {
        foreach (var (dir, d) in Files.ReportsNewestFirst())
        {
            if ((string?)d["tipo"] != "pontuacao_3d" || (int?)d["formato"] != Format || d["resultados"] is not JsonArray arr) continue;
            try
            {
                var list = arr.OfType<JsonObject>().Select(o => o.Deserialize<BenchResult>()!).ToList();
                return (dir, When(d), (bool?)d["rapido"] ?? true, list);
            }
            catch (JsonException) { }
        }
        return null;
    }

    private static string When(JsonObject d) =>
        DateTime.TryParse((string?)d["inicio"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t.ToString("dd/MM/yyyy HH:mm") : "";

    // -- teste de estresse ---------------------------------------------------------

    /// <summary>
    /// Teste de estresse no perfil atual, como o do 3DMark: 20 loops seguidos (metade de cada teste
    /// gráfico), sem aquecimento, porque a queda com o calor é justamente o que se mede. Passa com
    /// todos os loops completos, nenhum artefato e o pior loop com pelo menos 97% dos pontos do melhor.
    /// </summary>
    public static Stress3DResult Stress(AsusAcpi? asus, GpuHolder gpu, int loops, double loopSeconds, Func<bool> stop,
                                      Action<StressLoop> onLoop, Action<byte[]>? preview)
    {
        var result = new Stress3DResult { LoopsPlanned = loops };
        using var noEco = PowerThrottling.Off();
        using var r3d = Render3D.TryOpen(out string error);
        if (r3d is null)
        {
            result.Ok = false;
            result.Reason = error;
            return result;
        }
        try
        {
            var nvml = r3d.IsNvidia ? gpu.Get() : null;
            result.Adapter = r3d.AdapterName;
            r3d.MakeReference();
            int stopTemp = GpuTempStop(nvml?.SlowdownTemperature());
            Func<GpuReading> read = () => GpuReading.Read(nvml);
            for (int i = 1; i <= loops && !stop(); i++)
            {
                var gt1 = r3d.Run(Render3DScene.Geometria, loopSeconds / 2, read, stopTemp, stop, preview, skipSeconds: 0.5);
                var gt2 = gt1.Ok ? r3d.Run(Render3DScene.Sombreamento, loopSeconds / 2, read, stopTemp, stop, preview, skipSeconds: 0.5) : gt1;
                if (!gt1.Ok || !gt2.Ok)
                {
                    result.Ok = false;
                    result.Reason = $"loop {i}: {(gt1.Ok ? gt2 : gt1).Detail}";
                    break;
                }
                if (stop()) break;
                var loop = new StressLoop(i, GraphicsPoints(gt1.AvgFps, gt2.AvgFps), gt1.AvgFps, gt2.AvgFps,
                                          Math.Max(gt1.MaxGpuTemp, gt2.MaxGpuTemp), Math.Round((gt1.AvgGpuW + gt2.AvgGpuW) / 2, 1),
                                          (gt1.AvgCoreMhz + gt2.AvgCoreMhz) / 2);
                result.Loops.Add(loop);
                onLoop(loop);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or SharpGen.Runtime.SharpGenException)
        {
            result.Ok = false;
            result.Reason = ex.Message;
        }
        return result;
    }

    public static string StressSummary(Stress3DResult r)
    {
        if (r.Loops.Count == 0) return r.Ok ? "Nenhum loop terminou." : $"Não deu para rodar: {r.Reason}";
        string stab = r.StabilityPct is double s ? $"{s.ToString("0.0", CultureInfo.CurrentCulture)}%" : "?";
        if (r.Passed) return $"APROVADO: estabilidade de {stab} nos {r.Loops.Count} loops (mínimo {Stress3DResult.PassPct:0}%).";
        if (!r.Ok) return $"REPROVADO: {r.Reason}";
        if (r.Loops.Count < r.LoopsPlanned) return $"Interrompido no loop {r.Loops.Count} de {r.LoopsPlanned} (estabilidade até ali: {stab}).";
        return $"REPROVADO: estabilidade de {stab}, abaixo de {Stress3DResult.PassPct:0}%. O desempenho caiu com o calor: " +
               "veja nos loops quando o clock desceu.";
    }

    public static string SaveStress(string version, DateTime started, Stress3DResult r)
    {
        var data = Header("estresse_3d", version, started);
        data["perfil"] = r.Label;
        data["placa"] = r.Adapter;
        data["loops_planejados"] = r.LoopsPlanned;
        data["estabilidade_pct"] = r.StabilityPct;
        data["aprovado"] = r.Passed;
        data["falha"] = r.Ok ? "" : r.Reason;
        data["resultado"] = r.Passed ? "ok" : "falha";
        data["mensagem"] = StressSummary(r);
        data["loops"] = JsonSerializer.SerializeToNode(r.Loops);
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine($"Teste de estresse 3D do PerfilCerto {version} - {started:yyyy-MM-dd HH:mm}");
        sb.AppendLine($"Perfil {r.Label}, placa {r.Adapter}, {Res()}. {r.LoopsPlanned} loops de {StressLoopSeconds:0} s " +
                      "(metade geometria, metade sombreamento), sem aquecimento.");
        sb.AppendLine("Estabilidade = pontos do pior loop / do melhor loop. Passa com 97% ou mais, todos os loops e nenhum artefato.");
        sb.AppendLine(StressSummary(r));
        sb.AppendLine();
        sb.AppendLine("  loop  pontos  GT1 FPS  GT2 FPS  GPU MHz  GPU W  GPU °C");
        foreach (var l in r.Loops)
            sb.AppendLine($"  {l.Number,4} {l.Score,7} {l.Gt1Fps.ToString("0.0", inv),8} {l.Gt2Fps.ToString("0.0", inv),8} " +
                          $"{l.GpuMhz,8} {l.GpuW.ToString("0.0", inv),6} {l.GpuTemp,7}");
        return Write(data, started, sb.ToString());
    }

    /// <summary>O teste de estresse mais recente.</summary>
    public static (string Folder, string When, Stress3DResult Result)? LoadLastStress()
    {
        foreach (var (dir, d) in Files.ReportsNewestFirst())
        {
            if ((string?)d["tipo"] != "estresse_3d" || d["loops"] is not JsonArray arr) continue;
            try
            {
                var r = new Stress3DResult
                {
                    Label = (string?)d["perfil"] ?? "", Adapter = (string?)d["placa"] ?? "",
                    LoopsPlanned = (int?)d["loops_planejados"] ?? StressLoops, Reason = (string?)d["falha"] ?? "",
                };
                r.Ok = r.Reason.Length == 0;
                r.Loops.AddRange(arr.OfType<JsonObject>().Select(o => o.Deserialize<StressLoop>()!));
                return (dir, When(d), r);
            }
            catch (JsonException) { }
        }
        return null;
    }
}
