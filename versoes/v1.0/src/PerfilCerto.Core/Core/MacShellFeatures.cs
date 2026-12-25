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
        var cfg = Config.Load();
        cfg.EnsureRead();
        if (!cfg.MacShell && MacShellHost.OldRunning)
            return "O MacShell.exe separado está aberto. Use antes o botão Passar para o PerfilCerto.";
        Mark(key, cfg.MacShell, video);
        return cfg.MacShell ? MacShellHost.Restart(exe) : MacShellHost.Enable(exe, cfg);
    }

    /// <summary>Fecha, tira a função e reabre com as que sobraram; sem nenhuma, nada mais roda. null = deu certo.</summary>
    public static string? Uninstall(string exe, string key)
    {
        var cfg = Config.Load();
        cfg.EnsureRead();
        if (!cfg.MacShell)
        {
            Clear(key);
            return null;
        }
        bool last = !All.Any(f => f.Key != key && Installed(f.Key, true));
        if (!MacShellHost.Stop(TimeSpan.FromSeconds(10))) return "A barra não fechou a tempo; nada mudou. Tente de novo.";
        try
        {
            if (last)
            {
                cfg.MacShell = false;
                cfg.Save();
            }
            Clear(key);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MacShellHost.StartIfEnabled(exe, Config.Load().MacShell);      // o que estava aberto volta
            throw;
        }
        return last ? null : MacShellHost.StartIfEnabled(exe, true);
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
