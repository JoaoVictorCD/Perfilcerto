using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PerfilCerto.App.UI;

/// <summary>As chamadas do Windows da tela do jogo: janela em primeiro plano, atalho e posição por cima.</summary>
internal static class GameWindowNative
{
    public const int WmHotkey = 0x0312;
    public const uint EventForeground = 3;                    // EVENT_SYSTEM_FOREGROUND
    private const int GwlExStyle = -20;
    // O clique passa, não rouba o foco, fora do Alt+Tab
    private const long OverlayStyle = 0x20 | 0x80 | 0x08000000;     // WS_EX_TRANSPARENT | TOOLWINDOW | NOACTIVATE
    private const uint ModControlShift = 0x2 | 0x4, ModNoRepeat = 0x4000, VkF10 = 0x79;
    private static readonly IntPtr Topmost = new(-1);
    private const uint NoSize = 0x1, NoActivate = 0x10;

    public delegate void WinEvent(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);

    public static IntPtr HookForeground(WinEvent callback) =>
        SetWinEventHook(EventForeground, EventForeground, IntPtr.Zero, callback, 0, 0, 0);

    public static void Unhook(IntPtr hook) => UnhookWinEvent(hook);

    /// <summary>Ctrl+Shift+F10. false = outro programa já usa.</summary>
    public static bool RegisterShortcut(IntPtr hwnd, int id) => RegisterHotKey(hwnd, id, ModControlShift | ModNoRepeat, VkF10);

    public static void UnregisterShortcut(IntPtr hwnd, int id) => UnregisterHotKey(hwnd, id);

    public static void MakeOverlay(IntPtr hwnd) =>
        SetWindowLongPtrW(hwnd, GwlExStyle, (IntPtr)((long)GetWindowLongPtrW(hwnd, GwlExStyle) | OverlayStyle));

    public static void PlaceOnTop(IntPtr hwnd, int x, int y) => SetWindowPos(hwnd, Topmost, x, y, 0, 0, NoSize | NoActivate);

    /// <summary>Quantas vezes por segundo a tela atualiza; 0 = o Windows não disse.</summary>
    public static int RefreshHz(Screen screen)
    {
        var mode = new DevMode { Size = (ushort)Marshal.SizeOf<DevMode>() };
        return EnumDisplaySettingsW(screen.DeviceName, -1, ref mode) && mode.Frequency > 1 ? (int)mode.Frequency : 0;
    }

    /// <summary>DEVMODEW (wingdi.h): só o tamanho e a frequência interessam.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    private struct DevMode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(184)] public uint Frequency;
    }

    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEvent callback, uint pid, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr h, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtrW(IntPtr h, int index);
    [DllImport("user32.dll")] private static extern IntPtr SetWindowLongPtrW(IntPtr h, int index, IntPtr value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int height, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettingsW(string device, int mode, ref DevMode data);
}
