using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PerfilCerto.Core.Agent;

/// <summary>
/// Linhas de texto num pipe assíncrono, lidas e escritas por uma thread que espera parada.
/// ReadLine e WriteLine num pipe desses esperam com um Monitor por operação: quando quem termina e quem
/// espera disputam essa trava, o .NET cria um Event do Windows que só a coleta de lixo devolve. O agente
/// quase não gasta memória, a coleta não vem, e ele juntava uns 40 por minuto (medido em 25/12/2026).
/// Aqui a espera usa sempre o mesmo evento. Uma operação de cada vez.
/// </summary>
public sealed class PipeLines : IDisposable
{
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;
    private readonly AutoResetEvent _done = new(false);
    private readonly Action _signal;

    public PipeLines(Stream pipe)
    {
        _reader = new StreamReader(pipe, new UTF8Encoding(false));
        _writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
        _signal = () => _done.Set();
    }

    /// <summary>A próxima linha; null = o outro lado fechou.</summary>
    public string? Read()
    {
        ValueTask<string?> reading = _reader.ReadLineAsync(CancellationToken.None);
        var awaiter = reading.ConfigureAwait(false).GetAwaiter();
        if (!awaiter.IsCompleted)
        {
            awaiter.UnsafeOnCompleted(_signal);
            _done.WaitOne();
        }
        return awaiter.GetResult();
    }

    public void Write(string line)
    {
        var awaiter = _writer.WriteLineAsync(line).ConfigureAwait(false).GetAwaiter();
        if (!awaiter.IsCompleted)
        {
            awaiter.UnsafeOnCompleted(_signal);
            _done.WaitOne();
        }
        awaiter.GetResult();
    }

    public void Dispose()
    {
        try { _writer.Dispose(); } catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }      // o pipe pode já estar quebrado
        _reader.Dispose();
        _done.Dispose();
    }
}
