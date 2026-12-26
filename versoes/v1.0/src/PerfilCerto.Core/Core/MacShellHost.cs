using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace PerfilCerto.Core;

/// <summary>
/// A aparência do Mac (o MacShell) dentro do PerfilCerto: o mesmo .exe aberto com --aparencia, num
/// processo separado, sem administrador. Fechar ou atualizar a janela do PerfilCerto não derruba a
/// barra; um travamento da barra não derruba os perfis. Usa a mesma trava e o mesmo sinal de saída
/// do MacShell.exe antigo, então os dois nunca rodam juntos.
/// </summary>
public static class MacShellHost
{
    public const string Arg = "--aparencia";
    private const string VideoArg = "--papel ";
    private const string InstanceMutex = "MacShell_Instancia_v1";
    private const string QuitEvent = "MacShell_Sair_v1";

    /// <summary>Onde ficam config.txt, dock.txt, logo e papel de parede (os mesmos do MacShell antigo).</summary>
    public static string DataFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MacShell");

    /// <summary>O MacShell.exe compilado no PC pelo instalador antigo, se ainda existir.</summary>
    public static string OldExe => Path.Combine(DataFolder, "MacShell.exe");

    private static string StartupLink =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "MacShell.lnk");

    /// <summary>O atalho de inicialização do MacShell antigo, guardado enquanto o PerfilCerto cuida dele.</summary>
    private static string SavedLink => Path.Combine(Paths.DataDir, "MacShell.lnk.antes");

    /// <summary>Alguma cópia (a do PerfilCerto ou o MacShell.exe) está rodando.</summary>
    public static bool IsRunning => MutexExists(InstanceMutex);

    /// <summary>Acesso negado também é "existe": a trava é de uma cópia aberta como administrador, por exemplo.</summary>
    public static bool MutexExists(string name)
    {
        try
        {
            if (!Mutex.TryOpenExisting(name, out var m)) return false;
            m.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>O MacShell.exe separado está rodando.</summary>
    public static bool OldRunning
    {
        get
        {
            var list = Process.GetProcessesByName("MacShell");
            foreach (var p in list) p.Dispose();
            return list.Length > 0;
        }
    }

    /// <summary>O MacShell.exe antigo existe e dá para voltar a ele: o PerfilCerto está no lugar dele, ou guardou o atalho.</summary>
    public static bool CanGoBackToOld(bool enabled) => OldInstalled && !OldRunning && (enabled || File.Exists(SavedLink));

    public static bool OldInstalled => File.Exists(OldExe);

    /// <summary>Pede para fechar (ele devolve a barra do Windows) e espera até <paramref name="wait"/>.</summary>
    public static bool Stop(TimeSpan wait)
    {
        if (!IsRunning) return true;
        try
        {
            using var ev = EventWaitHandle.OpenExisting(QuitEvent);
            ev.Set();
        }
        catch (Exception ex) when (ex is WaitHandleCannotBeOpenedException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
        if (WaitFree(wait)) return true;
        // Último recurso: a barra do PerfilCerto não respondeu ao pedido. O vigia dela devolve a barra do Windows.
        KillStuck();
        return WaitFree(TimeSpan.FromSeconds(4));
    }

    /// <summary>Fechar, gravar e abrir são uma coisa só: sem isto, uma abertura à espera traria de volta o que
    /// acabou de ser desinstalado. Só em segundo plano, porque a espera chega a dezenas de segundos.</summary>
    internal static readonly object Gate = new();
    private static readonly TimeSpan OpenLimit = TimeSpan.FromSeconds(5);

    /// <summary>O processo recém-aberto leva um instante para pegar a trava; antes disso, Stop acharia que não há nada.</summary>
    private static void WaitOpen()
    {
        var clock = Stopwatch.StartNew();
        while (!IsRunning && clock.Elapsed < OpenLimit) Thread.Sleep(100);
    }

    private static bool WaitFree(TimeSpan wait)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < wait)
        {
            if (!IsRunning) return true;
            Thread.Sleep(200);
        }
        return !IsRunning;
    }

    /// <summary>Encerra a barra aberta com --aparencia (nunca o vigia dela, nem o MacShell.exe antigo).</summary>
    private static void KillStuck()
    {
        foreach (var (pid, cmd) in Processes())
        {
            if (cmd.Contains("--vigia", StringComparison.Ordinal) || pid == Environment.ProcessId) continue;
            try
            {
                using var p = Process.GetProcessById(pid);
                p.Kill();
                p.WaitForExit(3000);
                Log.Info($"Aparência: {(cmd.Contains(VideoArg, StringComparison.Ordinal) ? "o papel animado" : "a barra")} (processo {pid}) não fechou ao pedido; encerrada");
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
    }

    /// <summary>Os processos abertos com --aparencia: a barra, o vigia dela e o vídeo.</summary>
    private static List<(int Pid, string CommandLine)> Processes()
    {
        var found = new List<(int, string)>();
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher(
                "SELECT ProcessId, CommandLine FROM Win32_Process WHERE CommandLine LIKE '%" + Arg + "%'");
            foreach (var o in searcher.Get())
                using (o) found.Add((Convert.ToInt32(o["ProcessId"]), o["CommandLine"] as string ?? ""));
        }
        catch (Exception ex) when (ex is System.Management.ManagementException or System.Runtime.InteropServices.COMException)
        {
            Log.Error("Aparência: não foi possível listar os processos da barra", ex);
        }
        return found;
    }

    /// <summary>A memória em uso agora, em MB: barra, widgets e vigia juntos, e o vídeo. null = não está aberto.
    /// Pergunta ao WMI, que demora: fora da thread da janela.</summary>
    public static (int? BarMb, int? VideoMb) MemoryInUse()
    {
        long bar = 0, video = 0;
        string? own = Path.GetFileName(Environment.ProcessPath);
        foreach (var (pid, cmd) in Processes())
            try
            {
                using var p = Process.GetProcessById(pid);
                if (!(p.ProcessName + ".exe").Equals(own, StringComparison.OrdinalIgnoreCase)) continue;
                if (cmd.Contains(VideoArg, StringComparison.Ordinal)) video += p.PrivateMemorySize64;
                else bar += p.PrivateMemorySize64;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }   // fechou agora
        static int? Mb(long bytes) => bytes == 0 ? null : (int)(bytes / (1024 * 1024));
        return (Mb(bar), Mb(video));
    }

    public static string DescribeMemory(int? barMb, int? videoMb)
    {
        if (barMb is null && videoMb is null) return "";
        string bar = barMb is int b ? $"{b:N0} MB no estilo Mac, sem contar o vídeo" : "";
        string video = videoMb is int v ? $"{v:N0} MB no papel animado" : "";
        return $"Memória em uso agora: {bar}{(bar.Length > 0 && video.Length > 0 ? "; " : "")}{video}.";
    }

    public static void Start(string exe) =>
        Process.Start(new ProcessStartInfo(exe, Arg) { UseShellExecute = false, WorkingDirectory = Directory.CreateDirectory(DataFolder).FullName })?.Dispose();

    /// <summary>
    /// Depois de uma atualização a barra da versão anterior pode ainda estar fechando: espera ela sair
    /// (até 30 s, em segundo plano) e abre a nova.
    /// </summary>
    public static void StartWhenFree(string? exe, bool enabled)
    {
        if (!enabled || exe is null) return;
        new Thread(() =>
        {
            bool free = WaitFree(TimeSpan.FromSeconds(30));
            lock (Gate)
            {
                // Pode ter sido desinstalada durante a espera
                var now = Config.Load();
                if (!now.Unread && !now.MacShell) return;
                if (!free && !Stop(TimeSpan.FromSeconds(8)))
                {
                    Log.Info("Aparência: a barra anterior continua aberta; nada a fazer agora");
                    return;
                }
                StartIfEnabled(exe, true);
                WaitOpen();
            }
        }) { IsBackground = true, Name = "aparencia-abrir" }.Start();
    }

    /// <summary>Na abertura do PerfilCerto e depois de uma atualização. null = nada a dizer; senão, por que não abriu.</summary>
    public static string? StartIfEnabled(string? exe, bool enabled)
    {
        if (!enabled || exe is null || IsRunning) return null;
        try
        {
            Start(exe);
            Log.Info("Aparência: MacShell aberto pelo PerfilCerto");
            return null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            Log.Error("Aparência: não foi possível abrir o MacShell", ex);
            return $"O estilo Mac não abriu: {Files.Reason(ex)}. Feche e abra o PerfilCerto para tentar de novo.";
        }
    }

    /// <summary>Fecha e abre de novo (para ler o config.txt), se estiver ligado pelo PerfilCerto.</summary>
    public static string? Restart(string exe)
    {
        lock (Gate)
        {
            if (!Stop(TimeSpan.FromSeconds(10))) return "O estilo Mac não fechou a tempo. Tente de novo.";
            return Open(exe);
        }
    }

    /// <summary>Abre e espera o processo assumir. Chamar com Gate.</summary>
    internal static string? Open(string exe)
    {
        string? problem = StartIfEnabled(exe, true);
        if (problem is null) WaitOpen();
        return problem;
    }

    /// <summary>
    /// Passa a rodar pelo PerfilCerto: fecha o MacShell.exe separado, guarda o atalho dele da
    /// inicialização (para não abrirem os dois) e abre o do PerfilCerto. null = deu certo.
    /// </summary>
    public static string? Enable(string exe, Config cfg)
    {
        lock (Gate) return EnableCore(exe, cfg);
    }

    private static string? EnableCore(string exe, Config cfg)
    {
        if (OldRunning && !Stop(TimeSpan.FromSeconds(10)))
            return "O MacShell.exe não fechou. Feche pelo menu dele (Sair) e tente de novo.";
        try
        {
            if (File.Exists(StartupLink)) File.Move(StartupLink, SavedLink, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Não deu para tirar o atalho do MacShell.exe da inicialização: {ex.Message}";
        }
        cfg.MacShell = true;
        cfg.Save();
        Log.Info("Aparência: o MacShell passou a rodar pelo PerfilCerto");
        return Open(exe);
    }

    /// <summary>Para de rodar pelo PerfilCerto e volta o MacShell.exe separado, se ele existir.</summary>
    public static string? Disable(Config cfg)
    {
        lock (Gate) return DisableCore(cfg);
    }

    private static string? DisableCore(Config cfg)
    {
        if (!Stop(TimeSpan.FromSeconds(10)))
            return "O estilo Mac não fechou a tempo. Tente de novo em alguns segundos.";
        cfg.MacShell = false;
        cfg.Save();
        string? problem = null;
        try
        {
            if (File.Exists(SavedLink) && !File.Exists(StartupLink)) File.Move(SavedLink, StartupLink);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = $"O atalho do MacShell.exe não voltou para a inicialização: {ex.Message}";
        }
        if (OldInstalled)
        {
            try
            {
                Process.Start(new ProcessStartInfo(OldExe) { UseShellExecute = true, WorkingDirectory = DataFolder })?.Dispose();
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
            {
                problem ??= $"O MacShell.exe não abriu: {Files.Reason(ex)}.";
            }
        }
        Log.Info("Aparência: o PerfilCerto parou de rodar o MacShell" + (OldInstalled ? "; MacShell.exe separado de volta" : ""));
        return problem;
    }

    /// <summary>Estado para o painel em Personalização.</summary>
    public static string Describe(bool enabled)
    {
        if (enabled)
            return IsRunning ? "Aberto agora. Abre junto com o PerfilCerto e lê os sensores dele em vez de medir de novo."
                             : "Instalado, mas fechado agora. Abre de novo ao clicar abaixo ou na próxima vez que o PerfilCerto abrir.";
        if (OldRunning)
            return "O MacShell.exe separado (compilado no PC) está rodando. Passar para o PerfilCerto fecha ele, guarda o atalho dele da inicialização e abre a mesma barra, com as mesmas configurações, pelo PerfilCerto.";
        return IsRunning ? "Nada instalado, mas ainda há um processo do estilo Mac aberto. Se ele não fechar em alguns segundos, reinicie o Windows."
                         : "Nada instalado: nenhum processo do estilo Mac fica aberto.";
    }
}
