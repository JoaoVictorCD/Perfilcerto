using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PerfilCerto.Core;

/// <summary>
/// Mede o tempo entre duas batidas do relógio da janela e o que a thread dela fez nesse meio-tempo, para o
/// registro dizer se a travada foi trabalho do PerfilCerto ou espera pelo Windows. Só para uma thread: a que chama.
/// </summary>
public sealed class FreezeWatch
{
    public readonly record struct Lap(double GapMs, double? CpuMs, double GcMs);

    private readonly Stopwatch _clock = new();
    private double? _cpuMs;
    private double _gcMs;

    /// <summary>O intervalo desde a chamada anterior, e recomeça a contar.</summary>
    public Lap Restart()
    {
        double? cpu = ThreadCpuMs();
        double gc = GC.GetTotalPauseDuration().TotalMilliseconds;
        var lap = new Lap(_clock.Elapsed.TotalMilliseconds, cpu - _cpuMs, gc - _gcMs);
        (_cpuMs, _gcMs) = (cpu, gc);
        _clock.Restart();
        return lap;
    }

    /// <summary>Para o registro: quanto a janela trabalhou e quanto só esperou.</summary>
    public static string Describe(Lap lap)
    {
        if (lap.CpuMs is not double cpu) return "sem dado do processador";
        string kind = cpu >= lap.GapMs / 2 ? "trabalhando" : "esperando";
        return $"{kind}: {cpu:0} ms de processador, {lap.GcMs:0} ms de limpeza de memória";
    }

    /// <summary>Tempo de processador desta thread; null se o Windows não informou.</summary>
    private static double? ThreadCpuMs() =>
        GetThreadTimes(GetCurrentThread(), out _, out _, out long kernel, out long user)
            ? (kernel + user) / (double)TimeSpan.TicksPerMillisecond : null;     // FILETIME: unidades de 100 ns, como os ticks

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetThreadTimes(IntPtr thread, out long creation, out long exit, out long kernel, out long user);
}
