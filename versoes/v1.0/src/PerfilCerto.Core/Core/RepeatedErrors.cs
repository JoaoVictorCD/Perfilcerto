using System;
using System.Collections.Generic;
using System.Linq;

namespace PerfilCerto.Core;

/// <summary>
/// Um erro que se repete (a cada segundo nos sensores, a cada quadro na janela) vai completo para o
/// registro uma vez; depois, só a contagem, no máximo uma linha por minuto. Em 21/12/2026, 265 erros
/// iguais em 12 s encheram o arquivo e apagaram o histórico. Quem chama garante uma thread por vez.
/// </summary>
public sealed class RepeatedErrors
{
    public static readonly TimeSpan CountEvery = TimeSpan.FromMinutes(1);
    /// <summary>Sem se repetir por esse tempo, o erro é esquecido: o próximo sai completo de novo.</summary>
    public static readonly TimeSpan ForgetAfter = TimeSpan.FromMinutes(10);

    private sealed class Entry
    {
        public required string Text;
        public DateTime LastSeen, LastWritten;
        public int Hidden;
    }

    private readonly Dictionary<string, Entry> _entries = new();

    /// <summary>true = escreva o erro completo; false = repetição, já contada.</summary>
    public bool ShouldWrite(string message, Exception? ex, DateTime now)
    {
        string key = KeyOf(message, ex);
        if (_entries.TryGetValue(key, out var known) && now - known.LastSeen < ForgetAfter)
        {
            known.LastSeen = now;
            known.Hidden++;
            return false;
        }
        string text = ex is null ? message : $"{message} ({ex.GetType().Name}: {ex.Message})";
        _entries[key] = new Entry { Text = text, LastSeen = now, LastWritten = now };
        return true;
    }

    /// <summary>O erro completo não pôde ser gravado: a próxima vez tenta de novo, em vez de só contar.</summary>
    public void Forget(string message, Exception? ex) => _entries.Remove(KeyOf(message, ex));

    /// <summary>Grava as contagens vencidas (ou todas, ao encerrar) e esquece os erros que pararam. A
    /// contagem que não pôde ser gravada (write devolve false) continua valendo.</summary>
    public void WriteCounts(DateTime now, Func<string, bool> write, bool all = false)
    {
        foreach (var (key, e) in _entries.ToList())
        {
            if (e.Hidden > 0 && (all || now - e.LastWritten >= CountEvery)
                && write($"{e.Text}: o mesmo erro se repetiu {e.Hidden} vez(es) desde {e.LastWritten:HH:mm:ss}"))
            {
                e.Hidden = 0;
                e.LastWritten = now;
            }
            if (e.Hidden == 0 && now - e.LastSeen >= ForgetAfter) _entries.Remove(key);
        }
    }

    /// <summary>O lugar do erro (primeira linha da pilha) entra na conta: a mesma mensagem em outro ponto
    /// do programa é outro erro.</summary>
    private static string KeyOf(string message, Exception? ex) =>
        $"{message}|{ex?.GetType().FullName}|{ex?.Message}|{ex?.StackTrace?.Split('\n', 2)[0]}";
}
