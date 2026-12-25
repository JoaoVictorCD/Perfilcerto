using System;
using System.ComponentModel;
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

    // Códigos do Windows (winerror.h), nos 16 bits baixos do HResult
    private const int SharingViolation = 32, LockViolation = 33, HandleDiskFull = 39, DiskFull = 112;

    /// <summary>O motivo da falha em português, para a tela: o .NET só traz o texto em inglês. O original vai no log.</summary>
    public static string Reason(Exception ex) => ex switch
    {
        UnauthorizedAccessException => "o Windows negou o acesso: o arquivo pode estar marcado como somente leitura ou em uso por outro programa",
        IOException when (ex.HResult & 0xFFFF) is SharingViolation or LockViolation => "outro programa está usando o arquivo",
        _ when IsDiskFull(ex) => "o disco está cheio",
        // Só o texto do Windows, que vem no idioma dele: o do .NET põe uma frase longa em inglês na frente
        Win32Exception { NativeErrorCode: not 0 } w => $"{new Win32Exception(w.NativeErrorCode).Message.TrimEnd('.', ' ')} (código {w.NativeErrorCode})",
        _ => ex.Message.TrimEnd('.', ' '),        // quem mostra põe o ponto
    };

    public static bool IsDiskFull(Exception ex) => ex is IOException && (ex.HResult & 0xFFFF) is HandleDiskFull or DiskFull;
}
