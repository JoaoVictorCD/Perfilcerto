using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace PerfilCerto.Hardware;

/// <summary>Hibernar o notebook e saber o que o Windows faz ao fechar a tampa.</summary>
public static class Hibernation
{
    private const uint LidActionNothing = 0, LidActionSleep = 1;     // 0 = nada, 1 = suspender, 2 = hibernar, 3 = desligar
    private const uint AdjustPrivileges = 0x20, PrivilegeEnabled = 0x2;
    private const int NotAllAssigned = 1300;          // ERROR_NOT_ALL_ASSIGNED
    private static readonly Guid SubButtons = new("4f971e89-eebd-4455-a8de-9e59040e7347");
    private static readonly Guid LidAction = new("5ca83367-6e45-459f-a27b-476b1d01c936");

    /// <summary>A hibernação existe e está ligada neste Windows.</summary>
    public static bool Allowed() => IsPwrHibernateAllowed();

    /// <summary>Fechar a tampa suspende, com esta fonte de energia? false também se o Windows não responder.</summary>
    public static bool LidSleeps(bool onAc) => ReadLidAction(onAc) == LidActionSleep;

    /// <summary>Fechar a tampa faz alguma coisa, com esta fonte de energia? Na dúvida, sim: quem pergunta só espera ela abrir.</summary>
    public static bool LidActs(bool onAc) => ReadLidAction(onAc) != LidActionNothing;

    private static uint? ReadLidAction(bool onAc)
    {
        if (PowerPlans.Active() is not Guid scheme) return null;
        Guid sub = SubButtons, setting = LidAction;
        uint error = onAc ? PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out uint action)
                          : PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out action);
        return error == 0 ? action : null;
    }

    /// <summary>Pede ao Windows para hibernar e só volta depois de acordar. Lança se ele recusar.</summary>
    public static void Enter()
    {
        EnableShutdownPrivilege();
        if (!SetSuspendState(true, false, false)) throw new Win32Exception();
    }

    /// <summary>A Microsoft exige este direito para SetSuspendState; todo usuário local o tem, mas desativado.</summary>
    private static void EnableShutdownPrivilege()
    {
        if (!OpenProcessToken(GetCurrentProcess(), AdjustPrivileges, out IntPtr token)) throw new Win32Exception();
        try
        {
            var wanted = new TokenPrivilege { Count = 1, Attributes = PrivilegeEnabled };
            if (!LookupPrivilegeValueW(null, "SeShutdownPrivilege", out wanted.Luid)) throw new Win32Exception();
            bool ok = AdjustTokenPrivileges(token, false, ref wanted, 0, IntPtr.Zero, IntPtr.Zero);
            int error = Marshal.GetLastWin32Error();  // com sucesso também: diz se o direito não foi dado
            if (!ok || error == NotAllAssigned) throw new Win32Exception(error);
        }
        finally { CloseHandle(token); }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TokenPrivilege                     // TOKEN_PRIVILEGES com um item só
    {
        public uint Count;
        public long Luid;
        public uint Attributes;
    }

    [DllImport("powrprof.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool IsPwrHibernateAllowed();
    [DllImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool SetSuspendState([MarshalAs(UnmanagedType.U1)] bool hibernate,
        [MarshalAs(UnmanagedType.U1)] bool force, [MarshalAs(UnmanagedType.U1)] bool disableWakeEvents);
    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")]
    private static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LookupPrivilegeValueW(string? system, string name, out long luid);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivilege wanted,
        uint previousLength, IntPtr previous, IntPtr returnLength);
}
