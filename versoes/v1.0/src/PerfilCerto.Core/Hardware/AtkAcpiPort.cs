using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PerfilCerto.Hardware;

/// <summary>O acesso direto ao dispositivo \\.\ATKACPI (só com administrador).</summary>
public sealed class AtkAcpiPort : IAcpiPort, IDisposable
{
    private readonly SafeFileHandle _handle;

    private AtkAcpiPort(SafeFileHandle handle) => _handle = handle;

    public static AtkAcpiPort? TryOpen()
    {
        var h = Native.CreateFileW(@"\\.\ATKACPI", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h.IsInvalid)
        {
            h.Dispose();
            return null;
        }
        return new AtkAcpiPort(h);
    }

    public byte[] Call(byte[] request)
    {
        var outBuf = new byte[16];
        if (!Native.DeviceIoControl(_handle, AsusAcpi.ControlCode, request, (uint)request.Length, outBuf, 16, out _, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "DeviceIoControl falhou");
        return outBuf;
    }

    public void Dispose() => _handle.Dispose();

    private static class Native
    {
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security,
            uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuf, uint inSize,
            byte[] outBuf, uint outSize, out uint returned, IntPtr overlapped);
    }
}
