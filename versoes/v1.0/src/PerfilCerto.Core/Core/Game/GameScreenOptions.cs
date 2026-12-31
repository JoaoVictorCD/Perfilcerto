using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace PerfilCerto.Core;

/// <summary>As escolhas da tela do jogo (config.json, "tela_do_jogo"). Desligada de início: só aparece para quem a ligar.</summary>
public sealed class GameScreenOptions
{
    public sealed record Option(string Key, string Label, string Default, params (string Value, string Name)[] Choices);

    public const string Section = "tela_do_jogo", Yes = "sim", No = "nao";
    public const string Enabled = "ligada", Corner = "canto", Size = "letra", Background = "fundo",
        Gpu = "placa", Cpu = "processador", Memory = "memorias", Graph = "grafico", Limit = "limite";
    public const string TopLeft = "cima-esquerda", TopRight = "cima-direita", BottomLeft = "baixo-esquerda", BottomRight = "baixo-direita";

    private static Option YesNo(string key, string label, string start) => new(key, label, start, (Yes, "Sim"), (No, "Não"));

    public static readonly Option[] All =
    [
        YesNo(Enabled, "Mostrar nos jogos", No),
        new(Corner, "Canto da tela", TopLeft, (TopLeft, "Cima esq."), (TopRight, "Cima dir."), (BottomLeft, "Baixo esq."), (BottomRight, "Baixo dir.")),
        new(Size, "Tamanho da letra", "14", ("12", "P"), ("14", "M"), ("18", "G"), ("22", "GG")),
        YesNo(Background, "Fundo escuro atrás do texto", Yes),
        YesNo(Gpu, "Placa de vídeo", Yes),
        YesNo(Cpu, "Processador", Yes),
        YesNo(Memory, "Memória da placa e do notebook", Yes),
        YesNo(Graph, "Gráfico do tempo de quadro", Yes),
        YesNo(Limit, "O que está limitando", Yes),
    ];

    private readonly Dictionary<string, string> _values;

    private GameScreenOptions(Dictionary<string, string> values) => _values = values;

    public string this[string key] => _values[key];
    public bool On(string key) => _values[key] == Yes;

    /// <summary>Valor ausente ou fora da lista (arquivo mexido à mão) vira o padrão.</summary>
    public static GameScreenOptions Read(Config cfg)
    {
        var saved = cfg.Root[Section] as JsonObject;
        return new(All.ToDictionary(o => o.Key, o =>
            saved?[o.Key] is JsonValue v && v.TryGetValue(out string? s) && o.Choices.Any(c => c.Value == s) ? s : o.Default));
    }

    public static void Write(Config cfg, string key, string value)
    {
        if (!All.Any(o => o.Key == key && o.Choices.Any(c => c.Value == value))) throw new ArgumentException($"{key}={value}");
        if (cfg.Root[Section] is not JsonObject section) cfg.Root[Section] = section = new JsonObject();
        section[key] = value;
    }
}
