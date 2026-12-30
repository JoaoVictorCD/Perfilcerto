using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PerfilCerto.Hardware;

/// <summary>
/// Uso, clock e consumo do processador pelos contadores oficiais do Windows
/// (PDH), com os nomes em inglês (funcionam em qualquer idioma). O consumo vem
/// do contador "Energy Meter", que expõe o medidor de energia do próprio chip
/// Intel (nem todo notebook tem).
/// </summary>
public sealed class CpuSensors : IDisposable
{
    private readonly object _gate = new();      // fechar no meio de uma leitura usaria contadores já soltos
    private IntPtr _query;
    private IntPtr _util, _perf, _energy, _cores;
    public int? BaseMhz { get; } = ReadBaseMhz();

    /// <param name="cores">Lê também cada núcleo (BusiestCore): só a tela do jogo precisa.</param>
    public CpuSensors(bool cores = false)
    {
        if (PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0) { _query = IntPtr.Zero; return; }
        _util = Add(@"\Processor Information(_Total)\% Processor Time");
        _perf = Add(@"\Processor Information(_Total)\% Processor Performance");
        _energy = Add(@"\Energy Meter(*)\Power");
        if (cores) _cores = Add(@"\Processor Information(*)\% Processor Time");
        PdhCollectQueryData(_query);
    }

    public bool HasPowerMeter => _energy != IntPtr.Zero;

    private IntPtr Add(string path) =>
        PdhAddEnglishCounterW(_query, path, IntPtr.Zero, out IntPtr c) == 0 ? c : IntPtr.Zero;

    /// <summary>Lê tudo de uma vez: uso %, clock MHz (estimado pelo % de desempenho × clock base) e consumo W.</summary>
    public (double? Util, int? Mhz, double? Watts) Sample()
    {
        lock (_gate)
        {
            if (_query == IntPtr.Zero) return (null, null, null);
            PdhCollectQueryData(_query);
            double? util = Value(_util), perf = Value(_perf);
            int? mhz = perf is double p && BaseMhz is int b ? (int)(b * p / 100) : null;
            return (util, mhz, ReadWatts());
        }
    }

    private double? Value(IntPtr counter)
    {
        if (counter == IntPtr.Zero) return null;
        return PdhGetFormattedCounterValue(counter, PdhFmtDouble, IntPtr.Zero, out PdhValue v) == 0 ? v.Double : null;
    }

    /// <summary>O uso do núcleo mais ocupado desde a última Sample.</summary>
    public double? BusiestCore()
    {
        lock (_gate)
        {
            double? busiest = null;
            foreach (var (name, value) in Values(_cores))
                if (!name.Contains("_Total", StringComparison.Ordinal) && value >= (busiest ?? 0)) busiest = Math.Min(value, 100);
            return busiest;
        }
    }

    private double? ReadWatts()
    {
        var values = Values(_energy);
        if (values.Count == 0) return null;
        double mw = values.Find(v => v.Name.Contains("pkg", StringComparison.OrdinalIgnoreCase)).Value;
        if (mw <= 0) foreach (var v in values) mw = Math.Max(mw, v.Value);
        return mw > 0 ? Math.Round(mw / 1000, 1) : null;
    }

    /// <summary>Todos os valores de um contador com vários itens; vazio = sem leitura.</summary>
    private static List<(string Name, double Value)> Values(IntPtr counter)
    {
        var values = new List<(string Name, double Value)>();
        if (counter == IntPtr.Zero) return values;
        uint size = 0;
        uint rc = PdhGetFormattedCounterArrayW(counter, PdhFmtDouble, ref size, out _, IntPtr.Zero);
        if (rc != PdhMoreData || size == 0) return values;
        IntPtr buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, PdhFmtDouble, ref size, out uint count, buf) != 0) return values;
            int itemSize = Marshal.SizeOf<PdhItem>();
            for (int i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<PdhItem>(buf + i * itemSize);
                values.Add((Marshal.PtrToStringUni(item.Name) ?? "", item.Value.Double));
            }
            return values;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private static int? ReadBaseMhz()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            return key?.GetValue("~MHz") is int v ? v : null;
        }
        catch (Exception) { return null; }
    }

    /// <summary>RAM em uso e total, em MB.</summary>
    public static (int UsedMb, int TotalMb)? Ram()
    {
        var m = new MemStatus { Length = (uint)Marshal.SizeOf<MemStatus>() };
        if (!GlobalMemoryStatusEx(ref m)) return null;
        return ((int)((m.TotalPhys - m.AvailPhys) / 1048576), (int)(m.TotalPhys / 1048576));
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_query != IntPtr.Zero) PdhCloseQuery(_query);
            _query = _util = _perf = _energy = _cores = IntPtr.Zero;      // os contadores foram junto
        }
    }

    private const uint PdhFmtDouble = 0x00000200;
    private const uint PdhMoreData = 0x800007D2;

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhValue { public uint Status; public double Double; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhItem { public IntPtr Name; public PdhValue Value; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemStatus
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQueryW(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out PdhValue value);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);
    [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(IntPtr query);
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MemStatus m);
}
