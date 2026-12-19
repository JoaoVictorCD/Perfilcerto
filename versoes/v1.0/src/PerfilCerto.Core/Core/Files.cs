using System.IO;
using System.Text;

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
}
