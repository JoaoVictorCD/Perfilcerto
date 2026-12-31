using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PerfilCerto.Core;

/// <summary>Funções que o diagnóstico (versão Python) confirmou neste PC.
/// Sem diagnóstico, tudo é tentado.</summary>
public sealed class Capabilities
{
    private readonly JsonObject? _root;
    private Capabilities(JsonObject? root) => _root = root;

    public static Capabilities Load()
    {
        try
        {
            if (File.Exists(Paths.CapabilitiesFile) &&
                JsonNode.Parse(File.ReadAllText(Paths.CapabilitiesFile)) is JsonObject o)
                return new Capabilities(o["funcoes"] as JsonObject ?? o);
        }
        catch (Exception ex) when (ex is IOException or JsonException) { }
        return new Capabilities(null);
    }

    public bool Allowed(string key)
    {
        try { return _root?[key]?.GetValue<bool>() ?? true; }
        catch (InvalidOperationException) { return true; }
    }
}
