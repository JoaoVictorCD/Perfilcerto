using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace PerfilCerto.Core;

/// <summary>Registro de eventos em perfilcerto.log (o mesmo arquivo da versão
/// Python): início e fim do programa, cada troca de perfil com o tempo de cada
/// etapa e qualquer erro. Quando passa de 1 MB, vira perfilcerto.log.1.</summary>
public static class Log
{
    private static readonly object Gate = new();

    public static void Info(string message) => Write("INFO", message);

    public static void Error(string message, Exception? ex = null) =>
        Write("ERRO", ex is null ? message : $"{message}\n{ex}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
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
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // registrar nunca pode derrubar o programa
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
