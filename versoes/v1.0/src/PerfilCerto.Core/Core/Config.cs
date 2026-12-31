using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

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
    /// <summary>Tentativas de leitura quando outro programa (antivírus, cópia de segurança) segura o arquivo.</summary>
    private const int ReadAttempts = 5;
    private const int FirstRetryMs = 20;          // dobra a cada tentativa: 300 ms no total

    private const string TryAgain = "Feche outros programas que usem o arquivo e tente de novo.";

    private readonly string _file;
    /// <summary>O arquivo existe, mas não deu para ler: os valores daqui são os padrões, não os do usuário.</summary>
    public bool Unread { get; }
    private JsonObject _loaded;                   // como estava no disco: o que difere daqui é mudança desta cópia
    public JsonObject Root { get; private set; }

    public static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private Config(string file, JsonObject root, bool unread = false)
    {
        _file = file;
        Unread = unread;
        _loaded = (JsonObject)root.DeepClone();
        Root = root;
    }

    public static Config Load(string? file = null)
    {
        file ??= Paths.ConfigFile;
        lock (Gate)
        {
            try
            {
                return new Config(file, Read(file) ?? new JsonObject());
            }
            catch (JsonException ex)
            {
                Log.Error("config.json ilegível; começando vazio (o arquivo é copiado antes de ser substituído)", ex);
                return new Config(file, new JsonObject());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Error("config.json não pôde ser lido agora; nada será gravado a partir desta leitura", ex);
                return new Config(file, new JsonObject(), unread: true);
            }
        }
    }

    /// <summary>null = o arquivo não existe. JsonException = conteúdo estragado.</summary>
    private static JsonObject? Read(string file)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                if (!File.Exists(file)) return null;
                return JsonNode.Parse(File.ReadAllText(file)) as JsonObject
                       ?? throw new JsonException("O conteúdo não é um objeto JSON.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < ReadAttempts)
            {
                Thread.Sleep(FirstRetryMs << (attempt - 1));
            }
        }
    }

    /// <summary>
    /// Grava de forma atômica (arquivo temporário + troca) só o que mudou nesta cópia: o que outra
    /// thread gravou desde a leitura continua lá. IOException = não deu para ler o arquivo, e nada foi gravado.
    /// </summary>
    public void Save()
    {
        EnsureRead();
        try { SaveCore(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"O config.json não foi gravado ({Files.Reason(ex)}). {TryAgain}", ex);
        }
    }

    /// <summary>Save para quem mostra a falha na tela: null = gravado; senão, a mensagem pronta (já no log).</summary>
    public string? TrySave()
    {
        try
        {
            Save();
            return null;
        }
        catch (IOException ex)
        {
            Log.Error("Configurações não gravadas", ex);
            return ex.Message;
        }
    }

    private void SaveCore()
    {
        lock (Gate)
        {
            JsonObject? current = null;
            try { current = Read(_file); }
            catch (JsonException ex)
            {
                string copy = $"{_file}.ruim-{DateTime.Now:yyyyMMdd-HHmmss-fff}";
                File.Copy(_file, copy);           // se a cópia falhar, o arquivo não é substituído
                Log.Error($"config.json ilegível; copiado para {copy} antes de gravar um novo", ex);
            }
            if (current is not null)
            {
                Merge(current, _loaded, Root);
                Root = current;
            }
            Files.WriteAtomic(_file, Root.ToJsonString(JsonOptions));
            _loaded = (JsonObject)Root.DeepClone();
        }
    }

    /// <summary>IOException se a leitura falhou: para quem não pode seguir como se a configuração estivesse vazia.</summary>
    public void EnsureRead()
    {
        if (Unread)
            throw new IOException($"O config.json não pôde ser lido, então nada foi gravado nele. {TryAgain}");
    }

    /// <summary>Aplica em target as diferenças entre before e after; objetos são comparados chave a chave.</summary>
    private static void Merge(JsonObject target, JsonObject before, JsonObject after)
    {
        foreach (var (key, _) in before)
            if (!after.ContainsKey(key)) target.Remove(key);
        foreach (var (key, value) in after)
        {
            bool existed = before.TryGetPropertyValue(key, out var old);
            if (existed && JsonNode.DeepEquals(old, value)) continue;
            if (old is JsonObject o && value is JsonObject v && target[key] is JsonObject t) Merge(t, o, v);
            else target[key] = value?.DeepClone();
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

    /// <summary>Trocar para o Economia ao sair da tomada e voltar depois (PlugSwitch). Desligado de início.</summary>
    public bool EconomyOnBattery
    {
        get => GetBool("economia_na_bateria");
        set => Root["economia_na_bateria"] = value;
    }

    /// <summary>A pessoa já ligou ou desligou a troca alguma vez: não precisa do aviso que a apresenta.</summary>
    public bool EconomyOnBatteryChosen => Root["economia_na_bateria"] is not null;

    /// <summary>O aviso que apresenta a troca ao sair da tomada já apareceu (só aparece uma vez).</summary>
    public bool PlugOfferShown
    {
        get => GetBool("aviso_da_tomada_visto");
        set => Root["aviso_da_tomada_visto"] = value;
    }

    /// <summary>O perfil a que voltar na tomada; null = o notebook não está numa saída da tomada já tratada.</summary>
    public string? PluggedProfile
    {
        get { try { return Root["perfil_da_tomada"]?.GetValue<string>(); } catch (InvalidOperationException) { return null; } }
        set => Root["perfil_da_tomada"] = value;
    }

    /// <summary>Quando o programa desistiu da placa pela última vez, em UTC (GpuHolder.Hung).</summary>
    public DateTime? GpuGaveUpAt
    {
        get
        {
            try
            {
                return DateTime.TryParse(Root["placa_travada_desde"]?.GetValue<string>(), CultureInfo.InvariantCulture,
                                         DateTimeStyles.RoundtripKind, out var at) ? at : null;
            }
            catch (InvalidOperationException) { return null; }
        }
        set => Root["placa_travada_desde"] = value?.ToString("O", CultureInfo.InvariantCulture);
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
