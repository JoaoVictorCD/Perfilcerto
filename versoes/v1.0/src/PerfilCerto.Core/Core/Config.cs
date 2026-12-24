using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PerfilCerto.Core;

/// <summary>
/// O config.json, compartilhado com a versão em Python. É lido e gravado como
/// um objeto JSON genérico: chaves que esta versão não conhece continuam
/// lá depois de gravar (a versão Python não perde nada).
/// </summary>
public sealed class Config
{
    public const string SourcePerfilCerto = "perfilcerto";
    public const string SourceFactory = "fabrica";

    private static readonly object Gate = new();
    private readonly string _file;
    public JsonObject Root { get; private set; }

    public static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private Config(string file, JsonObject root)
    {
        _file = file;
        Root = root;
    }

    public static Config Load(string? file = null)
    {
        file ??= Paths.ConfigFile;
        lock (Gate)
        {
            try
            {
                if (File.Exists(file) && JsonNode.Parse(File.ReadAllText(file)) is JsonObject obj)
                    return new Config(file, obj);
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                Log.Error("config.json ilegível; começando vazio", ex);
            }
            return new Config(file, new JsonObject());
        }
    }

    /// <summary>Grava de forma atômica (arquivo temporário + troca).</summary>
    public void Save()
    {
        lock (Gate)
        {
            Files.WriteAtomic(_file, Root.ToJsonString(JsonOptions));
        }
    }

    // -- perfis --------------------------------------------------------
    public Dictionary<string, Profile> Profiles
    {
        get
        {
            var result = new Dictionary<string, Profile>();
            if (Root["profiles"] is JsonObject profs)
                foreach (var (key, node) in profs)
                    if (node is JsonObject && node.Deserialize<Profile>() is Profile p)
                        result[key] = p;
            return result;
        }
    }

    /// <summary>Grava os perfis, mantendo as chaves que esta versão não conhece.</summary>
    public void SetProfiles(Dictionary<string, Profile> profiles)
    {
        if (Root["profiles"] is not JsonObject profs) Root["profiles"] = profs = new JsonObject();
        foreach (var (key, p) in profiles)
        {
            var node = (JsonObject)JsonSerializer.SerializeToNode(p)!;
            if (profs[key] is JsonObject old)
                foreach (var (k, v) in old)
                    if (!node.ContainsKey(k)) node[k] = v?.DeepClone();
            profs[key] = node;
        }
    }

    public bool HasProfiles => Root["profiles"] is JsonObject o && o.Count > 0;

    /// <summary>Se há o que aplicar: o Manual precisa estar configurado; os outros, medidos (ou os de fábrica escolhidos).</summary>
    public bool CanChoose(string profile) =>
        profile == ProfileNames.Manual ? Manual is not null : HasProfiles || Source == SourceFactory;

    public Profile? Manual
    {
        get => Root["manual"] is JsonObject o ? o.Deserialize<Profile>() : null;
        set => Root["manual"] = value is null ? null : JsonSerializer.SerializeToNode(value);
    }

    public string? ActiveProfile
    {
        get => Root["perfil_ativo"]?.GetValue<string>();
        set => Root["perfil_ativo"] = value;
    }

    public string Source
    {
        get
        {
            string? s = Root["fonte"]?.GetValue<string>();
            return s == SourceFactory ? SourceFactory : SourcePerfilCerto;
        }
        set => Root["fonte"] = value;
    }

    /// <summary>A pasta que a galeria de papéis de parede mostra (Personalização).</summary>
    public string? WallpaperFolder
    {
        get { try { return Root["pasta_papeis"]?.GetValue<string>(); } catch (InvalidOperationException) { return null; } }
        set => Root["pasta_papeis"] = value;
    }

    /// <summary>De onde veio a imagem de papel de parede em uso (para a galeria marcar a atual).</summary>
    public string? WallpaperSource
    {
        get { try { return Root["papel_origem"]?.GetValue<string>(); } catch (InvalidOperationException) { return null; } }
        set => Root["papel_origem"] = value;
    }

    /// <summary>A aparência do Mac (MacShell) roda pelo PerfilCerto, que a abre junto com ele.</summary>
    public bool MacShell
    {
        get => GetBool("aparencia_macshell");
        set => Root["aparencia_macshell"] = value;
    }

    public bool EcoGpuInEconomy
    {
        get => GetBool("eco_gpu_economia");
        set => Root["eco_gpu_economia"] = value;
    }


    /// <summary>Limite de carga da bateria escolhido (60, 80 ou 100); null = o PerfilCerto não mexe.</summary>
    public int? ChargeLimit
    {
        get
        {
            try { return Root["limite_carga"]?.GetValue<int>(); }
            catch (InvalidOperationException) { return null; }
        }
        set => Root["limite_carga"] = value;
    }

    /// <summary>Carga até 100% uma vez em andamento.</summary>
    public bool ChargeFullOnce
    {
        get => GetBool("carga_completa");
        set => Root["carga_completa"] = value;
    }

    public bool GetBool(string key)
    {
        try { return Root[key]?.GetValue<bool>() ?? false; }
        catch (InvalidOperationException) { return false; }
    }

    public void SetBool(string key, bool value) => Root[key] = value;

    // -- curvas de ventoinha de fábrica ---------------------------------
    /// <summary>{modo: {"cpu": curva, "gpu": curva}}, lidas da BIOS uma vez e guardadas.</summary>
    public Dictionary<int, Dictionary<string, List<int[]>>>? FactoryCurves
    {
        get
        {
            if (Root["curvas_fabrica"] is not JsonObject obj || obj.Count == 0)
                return null;
            var result = new Dictionary<int, Dictionary<string, List<int[]>>>();
            foreach (var (mode, fans) in obj)
            {
                if (!int.TryParse(mode, out int m) || fans is not JsonObject f)
                    continue;
                var map = new Dictionary<string, List<int[]>>();
                foreach (var (fan, curve) in f)
                    if (curve is JsonArray arr)
                        map[fan] = arr.Deserialize<List<int[]>>() ?? new List<int[]>();
                result[m] = map;
            }
            return result.Count > 0 ? result : null;
        }
        set
        {
            if (value is null) { Root.Remove("curvas_fabrica"); return; }
            var obj = new JsonObject();
            foreach (var (mode, fans) in value)
            {
                var f = new JsonObject();
                foreach (var (fan, curve) in fans)
                    f[fan] = JsonSerializer.SerializeToNode(curve);
                obj[mode.ToString()] = f;
            }
            Root["curvas_fabrica"] = obj;
        }
    }
}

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
