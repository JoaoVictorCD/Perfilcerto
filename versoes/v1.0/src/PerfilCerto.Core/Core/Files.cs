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

    /// <summary>Os relatórios (relatorios/AAAA-MM-DD_HHMMSS/relatorio.json), do mais novo para o mais velho.
    /// Os ilegíveis são pulados.</summary>
    public static IEnumerable<(string Folder, JsonObject Data)> ReportsNewestFirst()
    {
        string root = Path.Combine(Paths.DataDir, "relatorios");
        if (!Directory.Exists(root)) yield break;
        foreach (string dir in Directory.GetDirectories(root).OrderByDescending(d => Path.GetFileName(d), System.StringComparer.Ordinal))
        {
            JsonObject? data = null;
            try
            {
                string file = Path.Combine(dir, "relatorio.json");
                if (File.Exists(file)) data = JsonNode.Parse(File.ReadAllText(file)) as JsonObject;
            }
            catch (System.Exception ex) when (ex is IOException or JsonException) { }
            if (data is not null) yield return (dir, data);
        }
    }
}
