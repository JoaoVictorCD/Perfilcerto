using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PerfilCerto.Core;

/// <summary>
/// O resumo da última verificação de drivers, para a aba não voltar vazia ao reabrir o programa. Guarda só a
/// data e os nomes, sem os links: para instalar, é preciso verificar de novo, porque a lista pode ter mudado.
/// </summary>
/// <param name="Missing">O que a ASUS não mandou nessa verificação (ver DriverCheck.Missing).</param>
/// <param name="NvidiaNote">Por que a placa NVIDIA foi comparada só com a lista da ASUS (ver DriverCheck.NvidiaNote).</param>
public sealed record LastDriverCheck(DateTime When, IReadOnlyList<string> New, bool BiosNew, string? Missing = null,
                                     string? NvidiaNote = null)
{
    private const string Key = "drivers_verificacao";
    private const string Stamp = "yyyy-MM-ddTHH:mm:ss";

    public static LastDriverCheck From(IEnumerable<DriverItem> items, DateTime when, string? missing = null, string? nvidiaNote = null)
    {
        var news = items.Where(d => d.Status == "nova").ToList();
        return new LastDriverCheck(when, news.Select(d => d.Title).ToList(), news.Any(d => d.IsBios), missing, nvidiaNote);
    }

    /// <summary>null = nunca verificado, ou o que está gravado não dá para ler.</summary>
    public static LastDriverCheck? Load(Config cfg)
    {
        try
        {
            if (cfg.Root[Key] is not JsonObject o
                || !DateTime.TryParseExact((string?)o["quando"], Stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var when)
                || o["novos"] is not JsonArray titles) return null;
            return new LastDriverCheck(when, titles.Select(t => (string?)t ?? "").Where(t => t != "").ToList(), (bool?)o["bios"] ?? false,
                                       (string?)o["faltou"], (string?)o["nvidia"]);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or JsonException) { return null; }
    }

    public void Save(Config cfg)
    {
        cfg.Root[Key] = new JsonObject
        {
            ["quando"] = When.ToString(Stamp, CultureInfo.InvariantCulture),
            ["novos"] = new JsonArray(New.Select(t => (JsonNode?)JsonValue.Create(t)).ToArray()),
            ["bios"] = BiosNew,
            ["faltou"] = Missing,
            ["nvidia"] = NvidiaNote,
        };
        cfg.Save();
    }

    public string Describe()
    {
        string head = $"Última verificação: {When.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)}. ";
        string nvidia = NvidiaNote is null ? "" : $" A placa NVIDIA não foi comparada com o site da NVIDIA: {NvidiaNote}";
        if (New.Count == 0 && Missing is null) return head + (NvidiaNote is null ? "Estava tudo em dia." : "Pela lista da ASUS, estava tudo em dia." + nvidia);
        if (New.Count == 0) return head + $"Ficou incompleta: a ASUS não mandou {Missing}. Verifique de novo." + nvidia;
        return head + $"{New.Count} {(New.Count == 1 ? "atualização disponível" : "atualizações disponíveis")}: {string.Join(", ", New)}." +
               (BiosNew ? " A da BIOS é feita à mão." : "") +
               (Missing is null ? "" : $" Ficou incompleta: a ASUS não mandou {Missing}.") + nvidia + " Verifique de novo para instalar.";
    }
}
