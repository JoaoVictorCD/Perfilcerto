using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PerfilCerto.Core;

/// <summary>
/// As opções do MacShell (config.txt, "chave=valor"), editadas pela aba Personalização. Troca só a linha da
/// opção e mantém os comentários; o que o arquivo não tiver vai no fim. O MacShell lê o arquivo ao abrir.
/// </summary>
public static class MacShellSettings
{
    /// <param name="For">As funções (MacShellFeatures) em que a opção vale; sem nenhuma delas, ela não aparece.</param>
    public sealed record Option(string Key, string Label, string Default, (string Value, string Name)[] Choices, params string[] For);

    private const string Bar = MacShellFeatures.Bar, Widgets = MacShellFeatures.Widgets;

    private static readonly (string, string)[] YesNo = { ("sim", "Sim"), ("nao", "Não") };

    public static readonly Option[] Options =
    {
        new("tema", "Tema do estilo Mac", "escuro", new[] { ("escuro", "Escuro"), ("claro", "Claro") }, Bar, Widgets),
        new("barra_solida", "Barra superior com cor sólida; o papel animado começa abaixo dela", "nao", YesNo, Bar),
        new("tamanho_icone", "Tamanho dos ícones do dock", "48", new[] { ("40", "P"), ("48", "M"), ("56", "G"), ("64", "GG") }, Bar),
        new("animacoes", "Ícones crescem ao passar o mouse", "sim", YesNo, Bar),
        new("bateria", "Porcentagem da bateria na barra", "sim", YesNo, Bar),
        new("icones_coloridos", "Ícones da barra coloridos (não: cinza, como no Mac)", "nao", YesNo, Bar),
        new("tecla_windows_abre_apps", "Tecla Windows abre os apps do MacShell (não: o Iniciar)", "sim", YesNo, Bar),
        new("esconder_barra_windows", "Esconder a barra de tarefas do Windows", "sim", YesNo, Bar),
        new("encolher_dock_maximizado", "Encolher o dock com janela maximizada", "sim", YesNo, Bar),
        new("esconder_dock_maximizado", "Esconder o dock com janela maximizada ou encaixada", "sim", YesNo, Bar),
        new("papel_animado_bateria", "Papel de parede animado na bateria", "pausar", new[] { ("pausar", "Pausar"), ("tocar", "Tocar") }, VideoKey),
    };

    /// <summary>Ligar e desligar cada função: gravadas aqui, mas escolhidas nos cartões (MacShellFeatures).</summary>
    private static readonly Option[] Switches =
    {
        new(Bar, "Barra superior, dock e busca", "sim", YesNo),
        new(Widgets, "Widgets de desempenho na área de trabalho", "sim", YesNo),
    };

    /// <summary>O texto embaixo das opções: do dock só se fala com a barra instalada.</summary>
    public static string Note(bool barInstalled) =>
        "Cada mudança grava no config.txt e reabre o estilo Mac (leva uns 3 segundos)." +
        (barInstalled ? " Os apps do dock se escolhem pelo próprio dock: botão direito > Editar apps do Dock." : "");

    private static IEnumerable<Option> Known => Options.Concat(Switches);

    /// <summary>A chave do vídeo do papel de parede animado (caminho; vazio = desligado).</summary>
    public const string VideoKey = "papel_animado";

    public static readonly string[] VideoExtensions = { ".mp4", ".m4v", ".mov", ".wmv" };

    /// <summary>O vídeo escolhido. Não diz "tocando": quem sabe disso é a barra, que o pausa e o fecha sozinha.</summary>
    public static string DescribeVideo(string video, bool exists, bool barRunning) =>
        $"Escolhido: {Path.GetFileName(video)}" +
        (!exists ? " (o arquivo não existe mais)."
         : barRunning ? ". Ele pausa sozinho quando algo cobre a tela e, se a opção estiver ligada, na bateria."
         : ". Só aparece com o estilo Mac aberto.");

    /// <summary>O vídeo configurado, ou null.</summary>
    public static string? Video(string? file = null)
    {
        file ??= File;
        if (!System.IO.File.Exists(file)) return null;
        foreach (string raw in System.IO.File.ReadAllLines(file))
        {
            string line = raw.Trim();
            int eq = line.IndexOf('=');
            if (line.StartsWith('#') || eq < 0 || !line[..eq].Trim().Equals(VideoKey, StringComparison.OrdinalIgnoreCase)) continue;
            string v = line[(eq + 1)..].Trim();
            return v.Length == 0 ? null : v;
        }
        return null;
    }

    /// <summary>
    /// Copia o vídeo para a pasta do MacShell (fora do OneDrive, sempre no disco) e o configura; null desliga.
    /// Devolve o caminho usado.
    /// </summary>
    public static string? SetVideo(string? source, string? file = null)
    {
        string? path = null;
        if (source is not null)
        {
            if (!VideoExtensions.Contains(Path.GetExtension(source).ToLowerInvariant()))
                throw new ArgumentException("Escolha um vídeo MP4, M4V, MOV ou WMV.");
            string folder = Directory.CreateDirectory(VideoCopies.DefaultFolder).FullName;
            path = Path.Combine(folder, Path.GetFileName(source));
            var from = new FileInfo(source);
            var to = new FileInfo(path);
            bool same = to.Exists && to.Length == from.Length && to.LastWriteTimeUtc >= from.LastWriteTimeUtc;
            if (!Path.GetFullPath(source).Equals(path, StringComparison.OrdinalIgnoreCase) && !same)
            {
                try { System.IO.File.Copy(source, path, overwrite: true); }
                catch (IOException)
                {
                    // A barra está tocando a cópia antiga deste vídeo: fecha e copia de novo
                    MacShellHost.Stop(TimeSpan.FromSeconds(10));
                    System.IO.File.Copy(source, path, overwrite: true);
                }
            }
        }
        SetLine(VideoKey, path ?? "", "Papel de parede animado: vídeo em loop atrás dos ícones (vazio: desligado)", file);
        return path;
    }

    public static string File => Path.Combine(MacShellHost.DataFolder, "config.txt");

    /// <summary>Os valores de hoje (o padrão do MacShell para o que o arquivo não tiver).</summary>
    public static Dictionary<string, string> Read(string? file = null)
    {
        var values = Known.ToDictionary(o => o.Key, o => o.Default);
        file ??= File;
        if (!System.IO.File.Exists(file)) return values;
        foreach (string raw in System.IO.File.ReadAllLines(file))
        {
            string line = raw.Trim();
            int eq = line.IndexOf('=');
            if (line.Length == 0 || line.StartsWith('#') || eq < 0) continue;
            string key = line[..eq].Trim().ToLowerInvariant();
            if (values.ContainsKey(key)) values[key] = Normalize(line[(eq + 1)..].Trim().ToLowerInvariant());
        }
        return values;
    }

    // O MacShell aceita "s", "true" e "1" como sim
    private static string Normalize(string v) => v is "s" or "true" or "1" ? "sim" : v is "n" or "false" or "0" or "não" ? "nao" : v;

    /// <summary>Grava uma opção (só valores da lista).</summary>
    public static void Write(string key, string value, string? file = null)
    {
        var option = Known.FirstOrDefault(o => o.Key == key) ?? throw new ArgumentException($"opção desconhecida: {key}");
        if (!option.Choices.Any(c => c.Value == value)) throw new ArgumentException($"valor inválido para {key}: {value}");
        SetLine(key, value, option.Label, file);
    }

    private static void SetLine(string key, string value, string label, string? file)
    {
        file ??= File;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var lines = System.IO.File.Exists(file) ? System.IO.File.ReadAllLines(file).ToList() : new List<string> { "# Configuracoes do MacShell" };
        int at = lines.FindIndex(l =>
        {
            string t = l.Trim();
            int eq = t.IndexOf('=');
            return !t.StartsWith('#') && eq > 0 && t[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase);
        });
        if (at >= 0) lines[at] = $"{key}={value}";
        else
        {
            lines.Add("");
            lines.Add($"# {label} (pelo PerfilCerto)");
            lines.Add($"{key}={value}");
        }
        // Inteiro ou nada: pela metade, a barra leria os padrões e abriria o que não está instalado
        Files.WriteAtomic(file, "\uFEFF" + string.Join("\r\n", lines) + "\r\n", flush: true);
    }
}
