using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace PerfilCerto.Core;

/// <summary>Uma verificação do diagnóstico (mesmos campos da versão Python).</summary>
public sealed class Check
{
    public const string Ok = "ok", Aviso = "aviso", Falha = "falha", NA = "n/a";
    public string Grupo { get; init; } = "";
    public string Nome { get; init; } = "";
    public string Estado { get; set; } = NA;
    public string Detalhe { get; set; } = "";
    public string Afeta { get; init; } = "";
    public double Segundos { get; set; }
    /// <summary>Não foi testado agora (placa desligada, ou o teste ainda não existe na v1):
    /// as funções que dependem dele mantêm o resultado do diagnóstico anterior.</summary>
    public bool NaoTestado { get; set; }

    /// <summary>Separa o que precisa de atenção (falhas antes dos avisos) do resto, que mantém a ordem original.</summary>
    public static (List<Check> Problems, List<Check> Others) Split(IReadOnlyList<Check> checks) =>
        (checks.Where(c => c.Estado == Falha).Concat(checks.Where(c => c.Estado == Aviso)).ToList(),
         checks.Where(c => c.Estado is not (Falha or Aviso)).ToList());

    public JsonObject ToJson() => new()
    {
        ["grupo"] = Grupo, ["nome"] = Nome, ["estado"] = Estado, ["detalhe"] = Detalhe,
        ["afeta"] = Afeta, ["segundos"] = Math.Round(Segundos, 1),
    };

    public static Check FromJson(JsonNode n) => new()
    {
        Grupo = (string?)n["grupo"] ?? "", Nome = (string?)n["nome"] ?? "",
        Estado = (string?)n["estado"] ?? NA, Detalhe = (string?)n["detalhe"] ?? "",
        Afeta = (string?)n["afeta"] ?? "", Segundos = n["segundos"]?.GetValue<double>() ?? 0,
    };
}
