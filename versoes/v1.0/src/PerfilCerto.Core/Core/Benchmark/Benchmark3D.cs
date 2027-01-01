using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PerfilCerto.Hardware;

namespace PerfilCerto.Core;

/// <summary>
/// A medição da pontuação 3D e do teste de estresse no perfil atual: tarefa leve, aquecimento, os dois
/// testes gráficos e o de CPU, e a espera para esfriar entre perfis. Quem troca os perfis é o
/// aplicativo (App.RunBenchmark); a conta fica em BenchScore e o relatório em BenchReport.
/// </summary>
public static class Benchmark3D
{
    public const int StressLoops = 20;

    public const double StressLoopSeconds = 15;

    /// <summary>Antes de cada medição, o notebook esfria até aqui (ou até o tempo máximo).</summary>
    public const int CoolGpuC = 60, CoolCpuC = 70;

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
            // Fora da janela: sem a placa, Get() pode pedir ao Windows que a procure e levar segundos
            try { g = await Task.Run(() => gpu.Get()?.Temperature()) ?? asus?.GpuTemp(); } catch (Exception) { }
            try { c = asus?.CpuTemp(); } catch (Exception) { }
            bool cool = (g is null || g <= CoolGpuC) && (c is null || c <= CoolCpuC);
            double left = times.CoolMax - clock.Elapsed.TotalSeconds;
            if (cool || left <= 0) return (g, c);
            status($"esfriando antes de medir: GPU {g?.ToString() ?? "-"} °C, CPU {c?.ToString() ?? "-"} °C " +
                   $"(alvo {CoolGpuC}/{CoolCpuC} °C, no máximo mais {left:0} s)");
            await Task.Delay(1000, token);
        }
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

    /// <summary>Insiste um pouco, porque Get() só tenta a cada 10 s; menos no Eco, que está desligando a placa.</summary>
    private static Nvml? OpenNvml(GpuHolder gpu) => gpu.Get() ?? (gpu.Parked ? null : gpu.Acquire(new[] { 1, 2 }));

    /// <summary>Mede o perfil atual. Com a placa dedicada desligada (Eco), mede a integrada.</summary>
    /// <param name="heatRequired">Exige a temperatura até da placa que não é NVIDIA (TestedModel.HeatRequired); a da NVIDIA é sempre exigida.</param>
    public static BenchResult Measure(AsusAcpi? asus, GpuHolder gpu, BenchTimes times, Func<bool> stop, Action<string> phase,
                                      Action<byte[]>? preview, bool heatRequired)
    {
        var result = new BenchResult();
        // Antes até da tarefa leve; a placa que vai ser medida é conferida de novo depois de aberta
        if (!new HeatGuard(() => GpuReading.Read(gpu.Get()), heatRequired).CanStart()) return Fail(result, HeatGuard.NoHeatText);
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
            var nvml = r3d.IsNvidia ? OpenNvml(gpu) : null;
            result.Adapter = r3d.AdapterName;
            result.GpuPowerUnknown = nvml is null && !r3d.PowerInCpu;
            if (result.GpuPowerUnknown) result.LightW = null;      // parada, a placa também gasta, e isso não entrou na conta
            var guard = new HeatGuard(() => GpuReading.Read(nvml), HeatGuard.RequiredFor(r3d.IsNvidia, heatRequired));
            if (!guard.CanStart()) return Fail(result, HeatGuard.NoHeatText);
            Func<bool> halt = () => stop() || guard.Lost;
            r3d.MakeReference();                 // no clock deste perfil: quadros iguais entre si = estável
            int stopTemp = BenchScore.GpuTempStop(nvml?.SlowdownTemperature());
            if (nvml is not null) result.GpuStopC = stopTemp;

            phase($"aquecendo ({times.Warmup:0} s, não conta)");
            var warm = r3d.Run(Render3DScene.Geometria, times.Warmup, guard.Read, stopTemp, halt, preview);
            if (!warm.Ok) return Fail(result, warm);
            if (guard.Lost) return Fail(result, HeatGuard.LostText);

            using var cpuG = new CpuSampler(asus, 1000);
            phase($"teste gráfico 1, geometria ({times.Graphics:0} s)");
            var gt1 = r3d.Run(Render3DScene.Geometria, times.Graphics, guard.Read, stopTemp, halt, preview);
            if (!gt1.Ok) return Fail(result, gt1);
            if (guard.Lost) return Fail(result, HeatGuard.LostText);
            phase($"teste gráfico 2, sombreamento ({times.Graphics:0} s)");
            var gt2 = r3d.Run(Render3DScene.Sombreamento, times.Graphics, guard.Read, stopTemp, halt, preview);
            cpuG.Stop();
            if (!gt2.Ok) return Fail(result, gt2);
            if (guard.Lost) return Fail(result, HeatGuard.LostText);
            if (stop()) return Fail(result, "cancelado");

            result.Gt1Fps = gt1.AvgFps;
            result.Gt2Fps = gt2.AvgFps;
            result.LowFps = Math.Min(gt1.LowFps, gt2.LowFps);
            result.GraphicsScore = BenchScore.GraphicsPoints(gt1.AvgFps, gt2.AvgFps);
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
            result.CpuScore = BenchScore.CpuPoints(cpu.Mips);
        }
        result.Score = BenchScore.TotalPoints(result.GraphicsScore, result.CpuScore);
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
    /// Teste de estresse no perfil atual, como o do 3DMark: 20 loops seguidos (metade de cada teste
    /// gráfico), sem aquecimento, porque a queda com o calor é justamente o que se mede. Passa com
    /// todos os loops completos, nenhum artefato e o pior loop com pelo menos 97% dos pontos do melhor.
    /// </summary>
    public static Stress3DResult Stress(GpuHolder gpu, int loops, double loopSeconds, Func<bool> stop,
                                      Action<StressLoop> onLoop, Action<byte[]>? preview, bool heatRequired)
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
            var nvml = r3d.IsNvidia ? OpenNvml(gpu) : null;
            result.Adapter = r3d.AdapterName;
            var guard = new HeatGuard(() => GpuReading.Read(nvml), HeatGuard.RequiredFor(r3d.IsNvidia, heatRequired));
            if (!guard.CanStart())
            {
                result.Ok = false;
                result.Reason = HeatGuard.NoHeatText;
                return result;
            }
            Func<bool> halt = () => stop() || guard.Lost;
            r3d.MakeReference();
            int stopTemp = BenchScore.GpuTempStop(nvml?.SlowdownTemperature());
            for (int i = 1; i <= loops && !stop(); i++)
            {
                var gt1 = r3d.Run(Render3DScene.Geometria, loopSeconds / 2, guard.Read, stopTemp, halt, preview, skipSeconds: 0.5);
                var gt2 = gt1.Ok ? r3d.Run(Render3DScene.Sombreamento, loopSeconds / 2, guard.Read, stopTemp, halt, preview, skipSeconds: 0.5) : gt1;
                if (!gt1.Ok || !gt2.Ok)
                {
                    result.Ok = false;
                    result.Reason = $"loop {i}: {(gt1.Ok ? gt2 : gt1).Detail}";
                    break;
                }
                if (guard.Lost)
                {
                    result.Ok = false;
                    result.Reason = $"loop {i}: {HeatGuard.LostText}";
                    break;
                }
                if (stop()) break;
                var loop = new StressLoop(i, BenchScore.GraphicsPoints(gt1.AvgFps, gt2.AvgFps), gt1.AvgFps, gt2.AvgFps,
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
}
