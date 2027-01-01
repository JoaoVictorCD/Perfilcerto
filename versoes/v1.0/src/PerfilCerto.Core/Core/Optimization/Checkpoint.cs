using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PerfilCerto.Core;

/// <summary>
/// Progresso em JSON (checkpoint.json, o mesmo formato da versão Python). Gravado ANTES de
/// cada teste: se o PC travar, na próxima vez o passo em teste conta como reprovado.
/// </summary>
public sealed class Checkpoint
{
    private readonly string _path;
    public JsonObject Data { get; private set; } = new();

    public Checkpoint(string path)
    {
        _path = path;
        try
        {
            if (File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject o) Data = o;
        }
        catch (Exception ex) when (ex is IOException or JsonException) { Data = new JsonObject(); }
    }

    public static string DefaultPath => Path.Combine(Paths.DataDir, "checkpoint.json");

    public bool InProgress => Data.Count > 0 && (Data["result"] is null || Unfinished);

    public void Save()
    {
        Files.WriteAtomic(_path, Data.ToJsonString(Config.JsonOptions), flush: true);   // sobrevive a um travamento
    }

    /// <summary>Anota, antes de começar, o que vai ser testado: se o PC travar, a próxima tentativa sabe (Tuner).</summary>
    public void Begin(string phase, int core, int mem)
    {
        Data["testing"] = new JsonObject { ["fase"] = phase, ["core"] = core, ["mem"] = mem };
        Save();
    }

    /// <summary>O último teste da placa não terminou: o PC travou ou o programa foi fechado no meio.</summary>
    public bool Unfinished => Data["testing"] is not null;

    /// <summary>O teste terminou, aprovado ou não, sem travar o PC.</summary>
    public void End()
    {
        Data.Remove("testing");
        if (Data.Count == 0) Clear();                 // só havia isto (curva da CPU avulsa): não há otimização a continuar
        else Save();
    }

    /// <summary>Um valor já aprovado na busca falhou num teste seguinte: a próxima tentativa começa abaixo dele.</summary>
    public void Reject(string phase, int core, int mem)
    {
        if (Data["crashed"] is not JsonArray rejected) Data["crashed"] = rejected = new JsonArray();
        rejected.Add(new JsonObject { ["fase"] = phase, ["core"] = core, ["mem"] = mem });
        Save();
    }

    public void Clear()
    {
        Data = new JsonObject();
        try { File.Delete(_path); } catch (IOException) { }
    }

    public int? GetInt(string key) => Data[key] is JsonValue v && v.TryGetValue(out int i) ? i
                                    : Data[key] is JsonValue d && d.TryGetValue(out double x) ? (int)x : null;
    public double? GetDouble(string key) => Data[key] is JsonValue v && v.TryGetValue(out double d) ? d : null;
}
