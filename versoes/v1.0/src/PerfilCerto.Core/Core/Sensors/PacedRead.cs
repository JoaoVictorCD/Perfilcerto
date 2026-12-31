using System;
using System.Diagnostics;

namespace PerfilCerto.Core;

/// <summary>
/// Uma leitura da NVIDIA no ritmo dela: a que demora (a placa dormia) só se repete depois de 20 s, tempo
/// para a placa voltar a dormir, e até lá vale o valor anterior. Com a placa em uso ela é rápida e se
/// repete sempre.
/// </summary>
public sealed class PacedRead<T>(string name)
{
    private const double SlowMs = 150;
    private const int SlowEverySeconds = 20;
    private T _value = default!;
    private DateTime _next = DateTime.MinValue;

    public T Read(Func<T> read, Action<string, Stopwatch> slow)
    {
        if (DateTime.UtcNow < _next) return _value;
        var clock = Stopwatch.StartNew();
        _value = read();
        bool isSlow = clock.Elapsed.TotalMilliseconds >= SlowMs;
        _next = DateTime.UtcNow + TimeSpan.FromSeconds(isSlow ? SlowEverySeconds : 0);
        slow(name + (isSlow ? $" (placa dormindo?); próxima em {SlowEverySeconds} s" : ""), clock);
        return _value;
    }

    /// <summary>O valor guardado não vale mais: a próxima leitura é de verdade.</summary>
    public void Forget() => _next = DateTime.MinValue;
}
