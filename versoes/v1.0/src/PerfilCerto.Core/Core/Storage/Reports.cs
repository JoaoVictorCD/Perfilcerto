using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PerfilCerto.Core;

/// <summary>
/// Os relatórios em relatorios/AAAA-MM-DD_HHMMSS (relatorio.json, relatorio.txt e log.txt): nome da
/// pasta, datas, gravação e busca do mais recente de cada tipo. Um lugar só para o formato, que a
/// versão Python também lê.
/// </summary>
public static class Reports
{
    public const string JsonName = "relatorio.json", TextName = "relatorio.txt", LogName = "log.txt";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Root => Path.Combine(Paths.DataDir, "relatorios");

    /// <summary>O id e nome da pasta: AAAA-MM-DD_HHMMSS.</summary>
    public static string Id(DateTime started) => started.ToString("yyyy-MM-dd_HHmmss", Inv);

    /// <summary>Data e hora como ficam no JSON ("inicio", "fim").</summary>
    public static string Stamp(DateTime t) => t.ToString("yyyy-MM-ddTHH:mm:ss", Inv);

    /// <summary>Uma data do JSON para mostrar (dd/MM/aaaa HH:mm); se não der para ler, o texto como veio.</summary>
    public static string When(string? stamp) =>
        DateTime.TryParse(stamp, Inv, DateTimeStyles.None, out var t) ? t.ToString("dd/MM/yyyy HH:mm") : stamp ?? "";

    public static string CreateFolder(DateTime started)
    {
        string folder = Path.Combine(Root, Id(started));
        Directory.CreateDirectory(folder);
        return folder;
    }

    public static string TextFile(string folder) => Path.Combine(folder, TextName);

    /// <summary>Grava o JSON (de forma atômica) e o texto.</summary>
    public static void Write(string folder, JsonObject data, string text)
    {
        Files.WriteAtomic(Path.Combine(folder, JsonName), data.ToJsonString(Config.JsonOptions));
        File.WriteAllText(TextFile(folder), text, Encoding.UTF8);
    }

    // Tipo de cada relatório já lido (por arquivo e data de modificação): abrir uma aba não precisa
    // ler de novo todos os relatórios só para achar o tipo certo.
    private static readonly Dictionary<string, (DateTime Modified, string? Type)> TypeIndex = new();

    /// <summary>
    /// Os relatórios (relatorios/AAAA-MM-DD_HHMMSS/relatorio.json), do mais novo para o mais velho.
    /// Com wantType, só os desse tipo (o tipo vem de um índice em memória: cada arquivo é lido
    /// inteiro só quando é do tipo pedido). Os ilegíveis são pulados.
    /// </summary>
    public static IEnumerable<(string Folder, JsonObject Data)> NewestFirst(Func<string?, bool>? wantType = null)
    {
        if (!Directory.Exists(Root)) yield break;
        foreach (string dir in Directory.GetDirectories(Root).OrderByDescending(d => Path.GetFileName(d), StringComparer.Ordinal))
        {
            string file = Path.Combine(dir, JsonName);
            DateTime modified;
            try
            {
                if (!File.Exists(file)) continue;
                modified = File.GetLastWriteTimeUtc(file);
            }
            catch (IOException) { continue; }
            string? type;
            bool known;
            lock (TypeIndex) known = TypeIndex.TryGetValue(file, out var entry) && entry.Modified == modified;
            JsonObject? data = null;
            if (known)
            {
                lock (TypeIndex) type = TypeIndex[file].Type;
                if (wantType is not null && !wantType(type)) continue;
            }
            data = Read(file);
            if (data is null) continue;
            type = (string?)(data["tipo"] as JsonValue);
            lock (TypeIndex) TypeIndex[file] = (modified, type);
            if (wantType is null || wantType(type)) yield return (dir, data);
        }
    }

    /// <summary>Monta o índice de tipos (chamar em segundo plano ao abrir o programa).</summary>
    public static void WarmIndex()
    {
        foreach (var _ in NewestFirst(_ => false)) { }
    }

    private static JsonObject? Read(string file)
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(file)) as JsonObject;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
