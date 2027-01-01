using System.Collections.Generic;

namespace PerfilCerto.Core;

public sealed class TuneResult
{
    /// <summary>"ok", "instavel-de-fabrica", "instavel" (falhou depois do Tuner), "temperatura", "sem-temperatura", "sem-suporte" ou "cancelado".</summary>
    public string Status { get; set; } = "ok";
    public int CoreLimit { get; set; }
    public int MemLimit { get; set; }
    public int CoreFinal { get; set; }
    public int MemFinal { get; set; }
    public List<TuneStep> Steps { get; } = new();
    public string Message { get; set; } = "";
}
