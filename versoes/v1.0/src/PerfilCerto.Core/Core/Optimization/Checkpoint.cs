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

    public bool InProgress => Data.Count > 0 && Data["result"] is null;

    public void Save()
    {
        Files.WriteAtomic(_path, Data.ToJsonString(Config.JsonOptions), flush: true);   // sobrevive a um travamento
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
