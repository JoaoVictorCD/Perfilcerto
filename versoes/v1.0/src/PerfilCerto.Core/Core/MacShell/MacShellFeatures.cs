using System;
using System.IO;
using System.Linq;

namespace PerfilCerto.Core;

/// <summary>
/// As três funções do estilo Mac, instaladas e desinstaladas uma a uma. Instalar não baixa nada: o código já
/// vem no .exe (0,18 MB, medido em 25/12/2026) e só roda se pedido. Sem nenhuma instalada, nenhum processo do
/// MacShell fica aberto. As escolhas de cada uma continuam no config.txt para quando ela voltar.
/// </summary>
public static class MacShellFeatures
{
    public const string Bar = "barra", Widgets = "widgets", Video = MacShellSettings.VideoKey;

    public sealed record Feature(string Key, string Name, string What);

    public static readonly Feature[] All =
    {
        new(Bar, "Barra e dock", "Barra superior, dock e busca (Alt+Espaço) no lugar da barra de tarefas do Windows."),
        new(Widgets, "Widgets de desempenho", "Processador, memória, placa de vídeo, disco e rede na área de trabalho."),
        new(Video, "Papel de parede animado", "Um vídeo em loop atrás dos ícones. É a função que mais usa memória."),
    };

    /// <param name="running">O estilo Mac está ligado no PerfilCerto (Config.MacShell).</param>
    public static bool Installed(string key, bool running, string? file = null) =>
        running && (key == Video ? MacShellSettings.Video(file) is not null : MacShellSettings.Read(file)[key] == "sim");

    /// <summary>
    /// Instala uma função e abre (ou reabre) o processo. As outras ficam como estão; vindo de nada instalado,
    /// só esta entra. null = deu certo.
    /// </summary>
    /// <param name="video">O vídeo a usar, para o papel de parede animado.</param>
    public static string? Install(string exe, string key, string? video = null)
    {
        lock (MacShellHost.Gate) return InstallCore(exe, key, video);
    }

    private static string? InstallCore(string exe, string key, string? video)
    {
        var cfg = Config.Load();
        cfg.EnsureRead();
        if (!cfg.MacShell && MacShellHost.OldRunning)
            return "O MacShell.exe separado está aberto. Use antes o botão Passar para o PerfilCerto.";
        try { Mark(key, cfg.MacShell, video); }
        catch (Exception ex) when (cfg.MacShell && ex is (IOException or UnauthorizedAccessException))
        {
            MacShellHost.Open(exe);      // copiar o vídeo pode ter fechado a barra: ela volta como estava
            throw;
        }
        string? problem = cfg.MacShell ? MacShellHost.Restart(exe) : MacShellHost.Enable(exe, cfg);
        return problem is null ? null : $"A escolha ficou gravada, mas ainda não vale. {problem}";
    }

    /// <summary>Fecha, tira a função e reabre com as que sobraram; sem nenhuma, nada mais roda. null = deu certo.</summary>
    public static string? Uninstall(string exe, string key)
    {
        lock (MacShellHost.Gate) return UninstallCore(exe, key);
    }

    private static string? UninstallCore(string exe, string key)
    {
        var cfg = Config.Load();
        cfg.EnsureRead();
        if (!cfg.MacShell)
        {
            Clear(key);
            return null;
        }
        bool last = !All.Any(f => f.Key != key && Installed(f.Key, true));
        if (!MacShellHost.Stop(TimeSpan.FromSeconds(10))) return "O estilo Mac não fechou a tempo; nada mudou. Tente de novo.";
        try
        {
            Clear(key);
            if (last)
            {
                cfg.MacShell = false;
                cfg.Save();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MacShellHost.Open(exe);      // o que ainda estiver instalado volta; sem nada, o processo fecha sozinho
            throw;
        }
        return last ? null : MacShellHost.Open(exe);
    }

    /// <summary>Marca no config.txt. Vindo de nada instalado, desmarca as outras: o arquivo pode ser de antes.</summary>
    public static void Mark(string key, bool running, string? video = null, string? file = null)
    {
        if (!running)
            foreach (var other in All.Where(f => f.Key != key)) Clear(other.Key, file);
        if (key == Video) MacShellSettings.SetVideo(video ?? throw new ArgumentException("Escolha um vídeo."), file);
        else MacShellSettings.Write(key, "sim", file);
    }

    public static void Clear(string key, string? file = null)
    {
        if (key == Video) MacShellSettings.SetVideo(null, file);
        else MacShellSettings.Write(key, "nao", file);
    }
}
