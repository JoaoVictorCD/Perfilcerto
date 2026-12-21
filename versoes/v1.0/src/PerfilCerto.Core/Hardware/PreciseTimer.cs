using System;
using System.Runtime.InteropServices;

namespace PerfilCerto.Hardware;

/// <summary>Espera de alta resolução do Windows (o Thread.Sleep comum só acorda a cada ~15 ms).</summary>
internal sealed class PreciseTimer : IDisposable
{
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint access);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimer(IntPtr timer, ref long dueTime, int period, IntPtr completion, IntPtr arg,
                                                [MarshalAs(UnmanagedType.Bool)] bool resume);
    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    private const uint HighResolution = 0x2, AllAccess = 0x1F0003;
    private IntPtr _handle;

    public static PreciseTimer Create() => new() { _handle = CreateWaitableTimerExW(IntPtr.Zero, null, HighResolution, AllAccess) };

    public void Wait(double ms)
    {
        if (ms <= 0) return;
        long due = -(long)(ms * 10_000);              // negativo = relativo, em unidades de 100 ns
        if (_handle != IntPtr.Zero && SetWaitableTimer(_handle, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
            WaitForSingleObject(_handle, 1000);
        else
            System.Threading.Thread.Sleep((int)Math.Ceiling(ms));
    }

    public void Dispose()
    {
        if (_handle != IntPtr.Zero) CloseHandle(_handle);
        _handle = IntPtr.Zero;
    }
}
