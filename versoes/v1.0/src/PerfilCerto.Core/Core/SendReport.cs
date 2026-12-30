using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PerfilCerto.Core;

/// <summary>
/// O relatório para enviar: um .txt só, com o computador, o diagnóstico e o fim dos registros, sem nome de
/// usuário, do computador nem números de série. Fica no próprio PC; o programa não manda nada.
/// </summary>
public static class SendReport
{
    private const int MaxLogLines = 1500;

    /// <summary>Grava na pasta do diagnóstico e devolve o caminho. Gerar de novo traz os registros mais novos.</summary>
    public static string Create(DiagnosticReport diagnostic)
    {
        string file = Path.Combine(diagnostic.Folder, $"PerfilCerto-para-enviar-{Path.GetFileName(diagnostic.Folder)}.txt");
        Files.WriteAtomic(file, Build(diagnostic, Computer(), new[]
        {
            ("Registro da janela", Tail(Path.Combine(Paths.DataDir, "perfilcerto.log"))),
            ("Registro do agente", Tail(Path.Combine(Paths.DataDir, "agente.log"))),
        }, Environment.UserName, Environment.MachineName));
        return file;
    }

    public static string Build(DiagnosticReport diagnostic, IEnumerable<string> computer,
                               IEnumerable<(string Title, string Text)> logs, string user, string machine)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Computador");
        foreach (string line in computer) sb.AppendLine("  " + line);
        sb.AppendLine().AppendLine(Diagnostics.Text(diagnostic));
        foreach (var (title, text) in logs) sb.AppendLine($"== {title} (fim) ==").AppendLine(text);
        return Clean(sb.ToString(), user, machine);
    }

    // Nomes comuns de conta que também são palavras do relatório: trocá-los apagaria a informação ("ASUS").
    // Dentro de C:\Users\ eles saem do mesmo jeito.
    private static readonly string[] CommonNames = { "asus", "teste", "test", "user", "usuario", "usuário", "admin", "administrador", "windows", "nvidia", "intel", "amd", "perfilcerto" };

    /// <summary>Tira o que identifica a pessoa ou o aparelho.</summary>
    public static string Clean(string text, string user, string machine)
    {
        text = Regex.Replace(text, @"(\\+Users\\+)[^\\/\r\n""'<>|:*?]+", "$1<usuário>", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"[\w.+-]+@[\w-]+(\.[\w-]+)+", "<e-mail>");
        text = Regex.Replace(text, @"S-1-5-21(-\d+)+", "<conta>");
        text = Regex.Replace(text, @"\b([0-9A-F]{2}[:-]){5}[0-9A-F]{2}\b", "<endereço de rede>", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"\b((?:USB|HID|PCI|BTHENUM|USBSTOR)[\\#][^\\#\s]+[\\#])[^\\#\s""',;)]+", "$1<série>", RegexOptions.IgnoreCase);
        foreach (var (name, mark) in new[] { (machine, "<computador>"), (user, "<usuário>") })
            if (name.Length >= 3 && !CommonNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                text = Regex.Replace(text, $@"(?<!\w){Regex.Escape(name)}(?!\w)", mark, RegexOptions.IgnoreCase);
        return text;
    }

    /// <summary>As últimas linhas. O registro que passou de 1 MB continua no .1 (ver Log): por isso lê os dois.</summary>
    public static string Tail(string file)
    {
        if (!File.Exists(file)) return "(não existe)";
        try
        {
            var last = new Queue<string>();
            foreach (string part in new[] { file + ".1", file }.Where(File.Exists))
            {
                using var reader = new StreamReader(new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                while (reader.ReadLine() is string line)
                {
                    last.Enqueue(line);
                    if (last.Count > MaxLogLines) last.Dequeue();
                }
            }
            return string.Join(Environment.NewLine, last);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"(não deu para ler: {ex.Message})";
        }
    }

    /// <summary>Placa-mãe, BIOS e placas de vídeo, pelo registro (nada de número de série).</summary>
    private static List<string> Computer()
    {
        var lines = new List<string>();
        using (var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS"))
            foreach (var (name, label) in new[]
            {
                ("SystemManufacturer", "Fabricante"), ("SystemProductName", "Modelo"),
                ("BaseBoardManufacturer", "Fabricante da placa-mãe"), ("BaseBoardProduct", "Placa-mãe"),
                ("BIOSVersion", "BIOS"), ("BIOSReleaseDate", "Data da BIOS"), ("EnclosureType", "Tipo de gabinete (SMBIOS)"),
            })
                lines.Add($"{label}: {bios?.GetValue(name)?.ToString()?.Trim() ?? "não informado"}");
        lines.Add($"Acesso do PerfilCerto: {TestedModel.Level}");
        using var video = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
        foreach (string id in video?.GetSubKeyNames().Where(n => n.Length == 4 && n.All(char.IsAsciiDigit)) ?? Array.Empty<string>())
            using (var card = video!.OpenSubKey(id))
                if (card?.GetValue("DriverDesc") is string gpu)
                    lines.Add($"Placa de vídeo: {gpu}, driver {card.GetValue("DriverVersion") ?? "?"}");
        return lines;
    }
}
