using System.Runtime.InteropServices;

namespace PerfilCerto.Hardware;

/// <summary>Se a pessoa veria um aviso agora, segundo o Windows.</summary>
public static class UserNotice
{
    private const int AcceptsNotifications = 5;      // QUNS_ACCEPTS_NOTIFICATIONS (shellapi.h)

    /// <summary>false com a tela bloqueada, um programa em tela cheia ou uma apresentação, e se o Windows não responder.</summary>
    public static bool CanShow() => SHQueryUserNotificationState(out int state) == 0 && state == AcceptsNotifications;

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);
}
