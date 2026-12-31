using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Interop;
using PerfilCerto.Core;

namespace PerfilCerto.App.UI;

/// <summary>Avisa quando a tampa fecha. O aviso chega a uma janela escondida, na thread que a criou.</summary>
internal sealed class LidWatch : IDisposable
{
    private const int WmPowerBroadcast = 0x0218, PowerSettingChange = 0x8013;     // PBT_POWERSETTINGCHANGE
    private const int LengthOffset = 16, DataOffset = 20;                         // POWERBROADCAST_SETTING: Guid, DataLength, Data
    private static readonly Guid LidSwitch = new("ba3e0f4d-b817-4094-a2d1-d56379e6a0f3");   // 0 = fechada, 1 = aberta

    private readonly HwndSource _window;
    private readonly IntPtr _registration;
    private readonly Action _closed;
    private bool? _open;                              // null = o Windows ainda não disse; o primeiro aviso só conta o estado

    private long _closedAt;                           // Environment.TickCount64, que conta também o tempo dormindo

    /// <summary>A tampa está fechada agora.</summary>
    public bool Closed => _open == false;

    /// <summary>Há quanto tempo está fechada; null = aberta, ou o Windows ainda não disse.</summary>
    public TimeSpan? ClosedFor =>
        Closed ? TimeSpan.FromMilliseconds(Environment.TickCount64 - Interlocked.Read(ref _closedAt)) : null;

    public LidWatch(Action closed)
    {
        _closed = closed;
        _window = new HwndSource(new HwndSourceParameters("PerfilCerto tampa") { Width = 0, Height = 0, WindowStyle = 0 });
        _window.AddHook(OnMessage);
        Guid setting = LidSwitch;
        _registration = RegisterPowerSettingNotification(_window.Handle, ref setting, 0);    // DEVICE_NOTIFY_WINDOW_HANDLE
        if (_registration == IntPtr.Zero)
            Log.Info($"Sem o aviso da tampa ({new Win32Exception().Message}): com a placa travada, o notebook suspende em vez de hibernar");
    }

    private IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmPowerBroadcast || (int)wParam != PowerSettingChange || lParam == IntPtr.Zero
            || Marshal.PtrToStructure<Guid>(lParam) != LidSwitch
            || Marshal.ReadInt32(lParam, LengthOffset) != sizeof(int)) return IntPtr.Zero;
        bool open = Marshal.ReadInt32(lParam, DataOffset) != 0, closing = _open == true && !open;
        if (_open != open && !open) Interlocked.Exchange(ref _closedAt, Environment.TickCount64);
        _open = open;
        if (closing) _closed();
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_registration != IntPtr.Zero) UnregisterPowerSettingNotification(_registration);
        _window.RemoveHook(OnMessage);
        _window.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient, ref Guid setting, int flags);
    [DllImport("user32.dll")] private static extern bool UnregisterPowerSettingNotification(IntPtr registration);
}
