using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace PerfilCerto.Core;

/// <summary>
/// As opções do MacShell (config.txt, "chave=valor"), editadas pela aba Ajustes. Troca só a linha da
/// opção e mantém os comentários; o que o arquivo não tiver vai no fim. O MacShell lê o arquivo ao abrir.
/// </summary>
public static class MacShellSettings
{
    public sealed record Option(string Key, string Label, string Default, (string Value, string Name)[] Choices);

    private static readonly (string, string)[] YesNo = { ("sim", "SIM"), ("nao", "NÃO") };

    public static readonly Option[] Options =
    {
        new("tema", "Tema da barra e do dock", "escuro", new[] { ("escuro", "ESCURO"), ("claro", "CLARO") }),
        new("tamanho_icone", "Tamanho dos ícones do dock", "48", new[] { ("40", "P"), ("48", "M"), ("56", "G"), ("64", "GG") }),
        new("animacoes", "Ícones crescem ao passar o mouse", "sim", YesNo),
        new("widgets", "Widgets de desempenho na área de trabalho", "sim", YesNo),
        new("bateria", "Porcentagem da bateria na barra", "sim", YesNo),
        new("icones_coloridos", "Ícones da barra coloridos (não: cinza, como no Mac)", "nao", YesNo),
        new("tecla_windows_abre_apps", "Tecla Windows abre os apps do MacShell (não: o Iniciar)", "sim", YesNo),
        new("esconder_barra_windows", "Esconder a barra de tarefas do Windows", "sim", YesNo),
        new("encolher_dock_maximizado", "Encolher o dock com janela maximizada", "sim", YesNo),
        new("esconder_dock_maximizado", "Esconder o dock com janela maximizada", "sim", YesNo),
    };

    public static string File => Path.Combine(MacShellHost.DataFolder, "config.txt");

    /// <summary>Os valores de hoje (o padrão do MacShell para o que o arquivo não tiver).</summary>
    public static Dictionary<string, string> Read(string? file = null)
    {
        var values = Options.ToDictionary(o => o.Key, o => o.Default);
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
        var option = Options.FirstOrDefault(o => o.Key == key) ?? throw new ArgumentException($"opção desconhecida: {key}");
        if (!option.Choices.Any(c => c.Value == value)) throw new ArgumentException($"valor inválido para {key}: {value}");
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
            lines.Add($"# {option.Label} (pelo PerfilCerto)");
            lines.Add($"{key}={value}");
        }
        System.IO.File.WriteAllText(file, string.Join("\r\n", lines) + "\r\n", new UTF8Encoding(true));
    }
}
