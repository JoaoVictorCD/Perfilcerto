using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace PerfilCerto.Core;

/// <summary>Registro de eventos em perfilcerto.log (o mesmo arquivo da versão
/// Python): início e fim do programa, cada troca de perfil com o tempo de cada
/// etapa e qualquer erro (os repetidos, só contados: RepeatedErrors). Quando passa de 1 MB, vira perfilcerto.log.1.</summary>
public static class Log
{
    private static readonly object Gate = new();
    private static readonly RepeatedErrors Repeated = new();
    // Hora que nunca volta para trás: um acerto do relógio do Windows não segura as contagens.
    private static readonly DateTime Started = DateTime.Now;
    private static readonly Stopwatch Running = Stopwatch.StartNew();

    public static void Info(string message) => Write("INFO", message);

    public static void Error(string message, Exception? ex = null)
    {
        lock (Gate)
        {
            WriteCounts();                            // antes: um erro que volta não pode apagar a contagem anterior
            if (!Repeated.ShouldWrite(message, ex, Started + Running.Elapsed)) return;
            if (!Append("ERRO", ex is null ? message : $"{message}\n{ex}")) Repeated.Forget(message, ex);
        }
    }

    /// <summary>Ao encerrar: grava as contagens que ainda esperavam completar um minuto.</summary>
    public static void Flush()
    {
        lock (Gate) WriteCounts(all: true);
    }

    private static void WriteCounts(bool all = false) =>
        Repeated.WriteCounts(Started + Running.Elapsed, line => Append("ERRO", line), all);

    private static void Write(string level, string message)
    {
        lock (Gate)
        {
            WriteCounts();                            // a contagem de um erro que parou sai com a próxima linha
            Append(level, message);
        }
    }

    private static bool Append(string level, string message)
    {
        try
        {
            string file = Paths.LogFile;
            var info = new FileInfo(file);
            if (info.Exists && info.Length > 1_000_000)
            {
                File.Copy(file, file + ".1", overwrite: true);
                File.WriteAllText(file, "");
            }
            string thread = Thread.CurrentThread.Name ?? $"t{Environment.CurrentManagedThreadId}";
            File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss,fff} [{thread}] [v1 {level}] {message}{Environment.NewLine}");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;                             // registrar nunca pode derrubar o programa
        }
    }

    /// <summary>Uso: <c>using (Log.Timed("Etapa")) { ... }</c> registra quanto tempo levou.</summary>
    public static IDisposable Timed(string what) => new Timer(what);

    private sealed class Timer : IDisposable
    {
        private readonly string _what;
        private readonly Stopwatch _sw = Stopwatch.StartNew();
        public Timer(string what) => _what = what;
        public void Dispose()
        {
            if (_sw.Elapsed.TotalSeconds >= 0.05)
                Info($"{_what}: {_sw.Elapsed.TotalSeconds:0.00} s");
        }
    }
}
