using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PerfilCerto.Core;

/// <summary>Arquivos da pasta de dados.</summary>
public static class Files
{
    /// <summary>Grava num temporário e troca: se a energia cair no meio, o arquivo antigo continua inteiro.
    /// flush = espera chegar ao disco (checkpoint da otimização, que precisa sobreviver a um travamento).</summary>
    public static void WriteAtomic(string path, string content, bool flush = false)
    {
        string tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
        {
            fs.Write(new UTF8Encoding(false).GetBytes(content));
            if (flush) fs.Flush(flushToDisk: true);
        }
        File.Move(tmp, path, overwrite: true);
    }

    // Tipo de cada relatório já lido (por arquivo e data de modificação): abrir uma aba não precisa
    // ler de novo todos os relatórios só para achar o tipo certo.
    private static readonly Dictionary<string, (System.DateTime Modified, string? Type)> TypeIndex = new();

    /// <summary>
    /// Os relatórios (relatorios/AAAA-MM-DD_HHMMSS/relatorio.json), do mais novo para o mais velho.
    /// Com wantType, só os desse tipo (o tipo vem de um índice em memória: cada arquivo é lido
    /// inteiro só quando é do tipo pedido). Os ilegíveis são pulados.
    /// </summary>
    public static IEnumerable<(string Folder, JsonObject Data)> ReportsNewestFirst(System.Func<string?, bool>? wantType = null)
    {
        string root = Path.Combine(Paths.DataDir, "relatorios");
        if (!Directory.Exists(root)) yield break;
        foreach (string dir in Directory.GetDirectories(root).OrderByDescending(d => Path.GetFileName(d), System.StringComparer.Ordinal))
        {
            string file = Path.Combine(dir, "relatorio.json");
            System.DateTime modified;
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
    public static void WarmReportIndex()
    {
        foreach (var _ in ReportsNewestFirst(_ => false)) { }
    }

    private static JsonObject? Read(string file)
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(file)) as JsonObject;
        }
        catch (System.Exception ex) when (ex is IOException or JsonException or System.UnauthorizedAccessException)
        {
            return null;
        }
    }
}
