namespace PerfilCerto.Core;

/// <summary>O hardware visto pelo algoritmo (real ou simulado nos testes).</summary>
public interface ITuneBackend
{
    (OffsetRange Core, OffsetRange Mem) Ranges();
    void Apply(int core, int mem);
    Outcome Stress(double seconds);
    void Recover();                         // depois de uma queda do driver
}
