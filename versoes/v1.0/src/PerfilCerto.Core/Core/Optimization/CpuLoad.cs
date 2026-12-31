using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using PerfilCerto.Hardware;

namespace PerfilCerto.Core;

/// <summary>Carga em todos os núcleos com uma conta de resultado conhecido (como o cpu_stress.py).</summary>
public static class CpuLoad
{
    /// <summary>Conta de resultado conhecido: o mesmo número sempre. Um núcleo instável erra a conta.</summary>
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

    public sealed record Result(bool Ok, long RoundsOk, long RoundsBad, int Workers, int Rounds, double Seconds,
                                long MinThread = 0, long MaxThread = 0)
    {
        /// <summary>Trabalho do núcleo mais lento / do mais rápido. Bem abaixo de 1 = o Windows segurou parte das threads.</summary>
        public double Balance => MaxThread > 0 ? (double)MinThread / MaxThread : 1;

        /// <summary>Milhões de iterações por segundo, todos os núcleos juntos (o desempenho).</summary>
        public double Mips => Seconds > 0 ? RoundsOk * (double)Rounds / Seconds / 1e6 : 0;
    }

    public static Result Run(double seconds, int rounds = 100_000, int? workers = null, Func<bool>? stop = null)
    {
        int n = workers ?? Environment.ProcessorCount;
        long ok = 0, bad = 0;
        var perThread = new long[n];
        var sw = Stopwatch.StartNew();
        var threads = Enumerable.Range(0, n).Select(i => new Thread(() =>
        {
            PowerThrottling.OffForCurrentThread();
            ulong seed = 1000 + (ulong)i;
            ulong expected = Work(seed, rounds);
            long myOk = 0, myBad = 0;
            do                                // pelo menos uma conta: sem nenhuma, "sem erros" não provaria nada
            {
                if (Work(seed, rounds) == expected) myOk++;
                else myBad++;
            }
            while (sw.Elapsed.TotalSeconds < seconds && stop?.Invoke() != true);
            Interlocked.Add(ref ok, myOk);
            Interlocked.Add(ref bad, myBad);
            perThread[i] = myOk + myBad;
        }) { IsBackground = true, Name = $"cpu-{i}" }).ToList();
        using var noEco = PowerThrottling.Off();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        return new Result(bad == 0, ok, bad, n, rounds, sw.Elapsed.TotalSeconds, perThread.Min(), perThread.Max());
    }
}
