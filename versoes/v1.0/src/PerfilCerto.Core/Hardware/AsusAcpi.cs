using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PerfilCerto.Hardware;

/// <summary>
/// Conversa com a BIOS da ASUS pela interface ATKACPI, a mesma do Armoury Crate
/// e do G-Helper. Cada pedido é um DeviceIoControl com: método (DSTS = ler,
/// DEVS = escrever), tamanho dos argumentos, id do dispositivo e valor.
/// O PerfilCerto NÃO grava limites de potência (a BIOS do TUF F16 manteve o
/// limite até o G-Helper zerar, na v0.4.1).
/// </summary>
public sealed class AsusAcpi : IDisposable
{
    public const uint ControlCode = 0x0022240C;
    public const uint Dsts = 0x53545344;   // ler
    public const uint Devs = 0x53564544;   // escrever

    public const uint PerformanceMode = 0x00120075;
    public const uint TempCpu = 0x00120094;
    public const uint TempGpu = 0x00120097;
    public const uint CpuFan = 0x00110013;
    public const uint GpuFan = 0x00110014;
    public const uint FanCurveCpu = 0x00110024;
    public const uint FanCurveGpu = 0x00110025;
    public const uint GpuEco = 0x00090020;      // 1 = placa dedicada desligada
    public const uint GpuMux = 0x00090016;      // 0 = Ultimate (só a dedicada)
    public const uint GpuXg = 0x00090018;
    public const uint GpuDisplay = 0x00090030;

    private readonly IAcpiPort _port;
    private readonly bool _ownsPort;
    private readonly object _gate = new();     // monitor, bandeja e janela usam o mesmo acesso

    private AsusAcpi(IAcpiPort port, bool ownsPort)
    {
        _port = port;
        _ownsPort = ownsPort;
    }

    /// <summary>
    /// Abre a interface; null se o notebook não for ASUS (ou não tiver o driver). Sem administrador,
    /// os pedidos vão pelo agente (Elevation.Acpi) e a abertura confere que ele alcança a BIOS.
    /// </summary>
    public static AsusAcpi? TryOpen()
    {
        if (Elevation.Acpi is { } remote)
        {
            try
            {
                remote.Call(BuildCall(Dsts, PerformanceMode));
                return new AsusAcpi(remote, ownsPort: false);
            }
            catch (Exception) { return null; }
        }
        return AtkAcpiPort.TryOpen() is { } local ? new AsusAcpi(local, ownsPort: true) : null;
    }

    public void Dispose()
    {
        if (_ownsPort) (_port as IDisposable)?.Dispose();
    }

    // -- protocolo (separado para os testes) ------------------------------
    public static byte[] BuildCall(uint method, uint device, int value = 0)
    {
        var buf = new byte[16];
        BitConverter.GetBytes(method).CopyTo(buf, 0);
        BitConverter.GetBytes(8u).CopyTo(buf, 4);
        BitConverter.GetBytes(device).CopyTo(buf, 8);
        BitConverter.GetBytes(value).CopyTo(buf, 12);
        return buf;
    }

    public static byte[] BuildCallBytes(uint method, uint device, byte[] payload)
    {
        var buf = new byte[12 + payload.Length];
        BitConverter.GetBytes(method).CopyTo(buf, 0);
        BitConverter.GetBytes((uint)(4 + payload.Length)).CopyTo(buf, 4);
        BitConverter.GetBytes(device).CopyTo(buf, 8);
        payload.CopyTo(buf, 12);
        return buf;
    }

    /// <summary>Resultado de uma leitura: negativo = não suportado.</summary>
    public static int DecodeGet(byte[] raw) => BitConverter.ToInt32(raw, 0) - 65536;

    public static int? DecodeTemp(int v) => v > 0 && v < 120 ? v : null;

    /// <summary>A BIOS informa a rotação em centenas de RPM.</summary>
    public static int? DecodeFanRpm(int v)
    {
        if (v < 0) return null;
        int x = v & 0xFFFF;
        return x <= 120 ? x * 100 : null;
    }

    /// <summary>Na leitura das curvas, a BIOS troca Turbo e Silencioso (igual ao G-Helper).</summary>
    public static int FanModeArg(int mode) => mode switch { 1 => 2, 2 => 1, _ => 0 };

    public static List<int[]>? DecodeFanCurve(byte[] raw)
    {
        if (raw.Length < 16) return null;
        var pts = new List<int[]>();
        bool any = false;
        for (int i = 0; i < 8; i++)
        {
            int t = raw[i], v = raw[8 + i];
            if (t != 0) any = true;
            if (t > 120 || v > 100) return null;
            if (i > 0 && t < pts[i - 1][0]) return null;   // repetida é válida: o TUF F16 usa 70 °C quatro vezes
            pts.Add(new[] { t, v });
        }
        return any && pts[7][0] > pts[0][0] ? pts : null;
    }

    public static byte[] EncodeFanCurve(IReadOnlyList<int[]> pts)
    {
        if (pts.Count != 8) throw new ArgumentException("A curva precisa de 8 pontos.");
        var b = new byte[16];
        for (int i = 0; i < 8; i++)
        {
            b[i] = (byte)pts[i][0];
            b[8 + i] = (byte)pts[i][1];
        }
        return b;
    }

    /// <summary>Mesma regra do G-Helper (IsExternalDisplayConnected).</summary>
    public static bool ExternalDisplayFromStatus(int s) => s >= 0 && (((s >> 4) & s & 0xF) > 0);

    // -- chamadas -----------------------------------------------------------
    private byte[] Call(byte[] payload)
    {
        lock (_gate) return _port.Call(payload);
    }

    public int Get(uint device) => DecodeGet(Call(BuildCall(Dsts, device)));

    public bool Set(uint device, int value) => BitConverter.ToInt32(Call(BuildCall(Devs, device, value)), 0) == 1;

    public int? CpuTemp() => DecodeTemp(Get(TempCpu));
    public int? GpuTemp() => DecodeTemp(Get(TempGpu));
    public (int? Cpu, int? Gpu) FansRpm() => (DecodeFanRpm(Get(CpuFan)), DecodeFanRpm(Get(GpuFan)));

    public bool ModeSupported() => Get(PerformanceMode) >= 0;
    public bool SetMode(int mode) => Set(PerformanceMode, mode);

    /// <summary>Passa por outro modo e volta (versões antigas gravavam limites de potência).</summary>
    public bool ResetPowerLimits(int mode)
    {
        SetMode(mode != 0 ? 0 : 2);
        return SetMode(mode);
    }

    public byte[] FanCurveRaw(string fan, int mode) =>
        Call(BuildCall(Dsts, fan == "gpu" ? FanCurveGpu : FanCurveCpu, FanModeArg(mode)));


    /// <summary>Grava a curva no modo ATUAL (trocar de modo volta a curva de fábrica).</summary>
    public bool SetFanCurve(string fan, IReadOnlyList<int[]> pts) =>
        BitConverter.ToInt32(Call(BuildCallBytes(Devs, fan == "gpu" ? FanCurveGpu : FanCurveCpu, EncodeFanCurve(pts))), 0) == 1;

    public int EcoState() => Get(GpuEco);
    public bool MuxUltimate() => Get(GpuMux) == 0;
    public bool XgConnected() => Get(GpuXg) == 1;
    public bool ExternalDisplay() => ExternalDisplayFromStatus(Get(GpuDisplay));
    public bool SetEco(bool on) => Set(GpuEco, on ? 1 : 0);
}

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
