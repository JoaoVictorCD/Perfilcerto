using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using PerfilCerto.Core;

namespace PerfilCerto.Hardware;

/// <summary>
/// Os ajustes do Windows que o instalador do MacShell fazia, agora um por um, com desfazer. O valor de
/// antes de cada mudança fica no mesmo backup.json do instalador (%LOCALAPPDATA%\MacShell), então o
/// DESFAZER.bat antigo continua funcionando e o que ele já tinha guardado vale aqui. Os de HKLM
/// (máquina) vão pelo agente, que só aceita uma lista fechada (AgentPolicy.CheckMachineValue).
/// </summary>
public static class WindowsTweaks
{
    public sealed record Value(string Key, string Name, object? Data, RegistryValueKind Kind)
    {
        public bool Machine => Key.StartsWith(@"HKLM\", StringComparison.OrdinalIgnoreCase);
        public string SubKey => Key[5..];
        /// <summary>A chave no backup.json, no formato do PowerShell ("HKCU:\...|Nome").</summary>
        public string BackupKey => Key[..4] + ":" + Key[4..] + "|" + Name;
    }

    /// <summary>Um ajuste. Data null num valor binário = liga o bit 0 do byte 8 (barra em ocultar automaticamente).</summary>
    public sealed record Tweak(string Id, string Group, string Title, string What, string? After, Value[] Values);

    private const string Cdm = @"HKCU\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
    private const string Personalize = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    public const string StuckRects = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StuckRects3";

    private static Value D(string key, string name, int v) => new(key, name, v, RegistryValueKind.DWord);

    public static readonly Tweak[] All =
    {
        new("tema-escuro", "Aparência", "Tema escuro do Windows", "Janelas, menus e o Iniciar no escuro, combinando com a barra.", null,
            new[] { D(Personalize, "AppsUseLightTheme", 0), D(Personalize, "SystemUsesLightTheme", 0) }),
        new("transparencia", "Aparência", "Transparência", "Efeito de vidro em menus e na barra do Windows.", null,
            new[] { D(Personalize, "EnableTransparency", 1) }),
        new("barra-oculta", "Aparência", "Barra de tarefas do Windows em ocultar automaticamente",
            "O dock fica no lugar dela; ela aparece ao encostar o mouse embaixo.", "Vale ao reiniciar o Explorador.",
            new[] { new Value(StuckRects, "Settings", null, RegistryValueKind.Binary) }),
        new("bloqueio-senha", "Tela de bloqueio", "Direto para a senha",
            "Sem a tela do relógio que precisa ser arrastada.", null,
            new[] { D(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\Personalization", "NoLockScreen", 1) }),
        new("bloqueio-limpo", "Tela de bloqueio", "Sem clima, notícias e dicas na tela de bloqueio",
            "Também para o \"Windows em destaque\" de trocar a imagem sozinho.", null,
            new[]
            {
                D(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Lock Screen", "LockScreenWidgetsEnabled", 0),
                D(Cdm, "RotatingLockScreenEnabled", 0), D(Cdm, "RotatingLockScreenOverlayEnabled", 0),
                D(Cdm, "SubscribedContent-338387Enabled", 0),
            }),
        new("gpu-agendamento", "Desempenho", "Agendamento de GPU acelerado por hardware",
            "O driver da placa organiza a própria fila de trabalho. Bom para a RTX 5050.", "Vale depois de reiniciar o PC.",
            new[] { D(@"HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 2) }),
        new("modo-jogo", "Desempenho", "Modo de Jogo", "O Windows dá prioridade ao jogo aberto.", null,
            new[] { D(@"HKCU\Software\Microsoft\GameBar", "AutoGameModeEnabled", 1) }),
        new("inicio-rapido", "Desempenho", "Programas da inicialização sem espera",
            "Tira a espera artificial de alguns segundos ao entrar no Windows.", null,
            new[] { D(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize", "StartupDelayInMSec", 0) }),
        new("menus-rapidos", "Desempenho", "Menus mais rápidos", "Submenus abrem em 100 ms (o padrão é 400 ms).", "Vale ao entrar de novo no Windows.",
            new[] { new Value(@"HKCU\Control Panel\Desktop", "MenuShowDelay", "100", RegistryValueKind.String) }),
        new("sem-widgets", "Desempenho", "Widgets do Windows desligados",
            "O painel de notícias e clima roda em segundo plano e gasta memória.", null,
            new[] { D(@"HKLM\SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", 0) }),
        new("busca-local", "Desempenho", "Busca do Iniciar sem resultados da web", "A busca fica só no PC e mais rápida.", "Vale ao reiniciar o Explorador.",
            new[] { D(@"HKCU\Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1) }),
        new("sem-sugestoes", "Desempenho", "Sem dicas, sugestões e apps promovidos",
            "O Windows para de instalar apps de propaganda sozinho e de mostrar sugestões.", null,
            new[]
            {
                D(Cdm, "SubscribedContent-338388Enabled", 0), D(Cdm, "SubscribedContent-338389Enabled", 0),
                D(Cdm, "SubscribedContent-353694Enabled", 0), D(Cdm, "SubscribedContent-353696Enabled", 0),
                D(Cdm, "SystemPaneSuggestionsEnabled", 0), D(Cdm, "SilentInstalledAppsEnabled", 0), D(Cdm, "SoftLandingEnabled", 0),
            }),
        // Só os drivers: NoAutoUpdate, que corta também as correções de segurança, não entra aqui nem na lista do agente
        new("sem-drivers-update", "Windows Update", "Windows Update sem trocar drivers",
            "As correções de segurança do próprio Windows continuam chegando. Em troca, atualizar os drivers fica com você: placa de vídeo e ASUS na aba Drivers, " +
            "o resto no site do fabricante. Um aparelho novo pode precisar do driver instalado à mão.", "Não muda os drivers já instalados.",
            new[] { D(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "ExcludeWUDriversInQualityUpdate", 1) }),
    };

    /// <summary>Os valores de papel de parede que o backup guarda (para "voltar ao anterior").</summary>
    public static readonly Value[] WallpaperValues =
    {
        new(@"HKCU\Control Panel\Desktop", "WallPaper", null, RegistryValueKind.String),
        new(@"HKCU\Control Panel\Desktop", "WallpaperStyle", "10", RegistryValueKind.String),
        new(@"HKCU\Control Panel\Desktop", "TileWallpaper", "0", RegistryValueKind.String),
    };

    // -- estado -------------------------------------------------------------------------

    public static bool IsApplied(Tweak t) => t.Values.All(IsApplied);

    private static bool IsApplied(Value v)
    {
        object? now = Read(v);
        if (v.Data is null && v.Kind == RegistryValueKind.Binary)
            return now is byte[] b && b.Length > 8 && (b[8] & 1) == 1;
        return Same(now, v.Data);
    }

    /// <summary>Há valor de antes guardado para desfazer.</summary>
    public static bool CanUndo(Tweak t)
    {
        var backup = LoadBackup();
        return t.Values.Any(v => backup.ContainsKey(v.BackupKey));
    }

    public static bool CanUndo(IEnumerable<Value> values)
    {
        var backup = LoadBackup();
        return values.Any(v => backup.ContainsKey(v.BackupKey));
    }

    // -- aplicar e desfazer ---------------------------------------------------------------

    /// <summary>Guarda o valor de antes (se ainda não houver) e grava. Mudanças em HKLM vão pelo agente.</summary>
    public static void Apply(Tweak t)
    {
        foreach (var v in t.Values)
        {
            Remember(v);
            object data = v.Data ?? WithAutoHideBit(Read(v) as byte[])
                ?? throw new InvalidOperationException("a barra de tarefas ainda não gravou a posição dela");
            Write(v, data, v.Kind);
        }
    }

    /// <summary>Volta cada valor ao de antes (ou apaga, se não existia) e tira do backup. Lança erro se algum não voltou.</summary>
    public static void Undo(Tweak t)
    {
        var unreadable = Unreadable(t.Values, LoadBackup());
        Restore(t.Values);
        if (unreadable.Count > 0)
            throw new InvalidOperationException($"o valor de antes de {string.Join(", ", unreadable)} está ilegível no backup.json, " +
                                                "e por segurança não foi mexido; mude pelas Configurações do Windows");
    }

    /// <summary>Os valores que existiam antes, mas cujo conteúdo guardado não dá para ler: não há para onde voltar.</summary>
    public static List<string> Unreadable(IEnumerable<Value> values, IReadOnlyDictionary<string, Saved> backup) =>
        values.Where(v => backup.TryGetValue(v.BackupKey, out var s) && s.Existed && s.Data is null).Select(v => v.Name).ToList();

    public static void Restore(IEnumerable<Value> values)
    {
        var backup = LoadBackup();
        if (BackupLost)
            throw new InvalidOperationException("o backup.json, com os valores de antes, está estragado e sem cópia; mude pelas Configurações do Windows");
        var done = new List<string>();
        foreach (var v in values)
        {
            if (!backup.TryGetValue(v.BackupKey, out var saved)) continue;
            if (saved.Existed && saved.Data is null) continue;     // valor de antes ilegível: não arrisca
            if (saved.Existed) Write(v, saved.Data!, saved.Kind);
            else Delete(v);
            done.Add(v.BackupKey);
        }
        BackupFile.Update(b => done.Count(k => b.Remove(k)) > 0);
    }

    /// <summary>Guarda o valor atual no backup, se ainda não houver um.</summary>
    public static void Remember(Value v)
    {
        object? now = Read(v);
        RegistryValueKind kind = now is null ? v.Kind : KindOf(v);
        BackupFile.Update(b => b.TryAdd(v.BackupKey, new Saved(v.Key[..4] + ":" + v.Key[4..], v.Name, now is not null, now, kind)));
    }

    private static byte[]? WithAutoHideBit(byte[]? now)
    {
        if (now is null || now.Length <= 8) return null;
        var b = (byte[])now.Clone();
        b[8] |= 1;
        return b;
    }

    // -- registro ------------------------------------------------------------------------

    public static object? Read(Value v)
    {
        using var key = (v.Machine ? Registry.LocalMachine : Registry.CurrentUser).OpenSubKey(v.SubKey);
        return key?.GetValue(v.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
    }

    private static RegistryValueKind KindOf(Value v)
    {
        using var key = (v.Machine ? Registry.LocalMachine : Registry.CurrentUser).OpenSubKey(v.SubKey);
        try { return key?.GetValueKind(v.Name) ?? v.Kind; }
        catch (IOException) { return v.Kind; }
    }

    private static void Write(Value v, object data, RegistryValueKind kind)
    {
        if (v.Machine)
        {
            if (kind != RegistryValueKind.DWord || data is not int dword)
                throw new InvalidOperationException($"{v.Name}: só números (DWORD) na máquina");
            SetMachine(v.SubKey, v.Name, dword);
            return;
        }
        using var key = Registry.CurrentUser.CreateSubKey(v.SubKey, writable: true);
        key.SetValue(v.Name, data, kind);
    }

    private static void Delete(Value v)
    {
        if (v.Machine)
        {
            SetMachine(v.SubKey, v.Name, null);
            return;
        }
        using var key = Registry.CurrentUser.OpenSubKey(v.SubKey, writable: true);
        key?.DeleteValue(v.Name, throwOnMissingValue: false);
    }

    /// <summary>HKLM exige administrador: sem ele, vai pelo agente.</summary>
    private static void SetMachine(string subKey, string name, int? value)
    {
        if (Elevation.Windows is { } agent) agent.MachineValue(subKey, name, value);
        else SetMachineHere(subKey, name, value);
    }

    /// <summary>Grava (ou apaga, com null) um dos valores de máquina permitidos. Chamado com administrador.</summary>
    public static void SetMachineHere(string subKey, string name, int? value)
    {
        if (PerfilCerto.Core.Agent.AgentPolicy.CheckMachineValue(subKey, name, value) is string refused)
            throw new InvalidOperationException(refused);
        if (value is int v)
        {
            using var key = Registry.LocalMachine.CreateSubKey(subKey, writable: true);
            key.SetValue(name, v, RegistryValueKind.DWord);
        }
        else
        {
            using var key = Registry.LocalMachine.OpenSubKey(subKey, writable: true);
            key?.DeleteValue(name, throwOnMissingValue: false);
        }
    }

    public static bool Same(object? a, object? b) => (a, b) switch
    {
        (null, null) => true,
        (int x, int y) => x == y,
        (string x, string y) => x == y,
        (byte[] x, byte[] y) => x.SequenceEqual(y),
        _ => false,
    };

    // -- backup.json (o mesmo do instalador do MacShell e do DESFAZER.bat) -------------------

    public sealed record Saved(string Path, string Name, bool Existed, object? Data, RegistryValueKind Kind);

    private static readonly TweakBackup BackupFile = new(System.IO.Path.Combine(MacShellHost.DataFolder, "backup.json"));

    /// <summary>Na última leitura, o backup.json estava estragado e sem cópia boa.</summary>
    public static bool BackupLost => BackupFile.Lost;

    public static Dictionary<string, Saved> LoadBackup() => BackupFile.Load();


    public static Dictionary<string, Saved> ParseBackup(string? json)
    {
        var result = new Dictionary<string, Saved>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json)) return result;
        if (JsonNode.Parse(json) is not JsonObject root) throw new System.Text.Json.JsonException("o conteúdo não é um objeto JSON");
        foreach (var (k, node) in root)
        {
            if (node is not JsonObject o) continue;
            Enum.TryParse((string?)o["Tipo"] ?? "DWord", ignoreCase: true, out RegistryValueKind kind);
            result[k] = new Saved((string?)o["Caminho"] ?? "", (string?)o["Nome"] ?? "", (bool?)o["Existia"] ?? false,
                                  FromJson(o["Valor"], kind), kind);
        }
        return result;
    }

    public static string FormatBackup(IReadOnlyDictionary<string, Saved> backup)
    {
        var root = new JsonObject();
        foreach (var (k, s) in backup)
            root[k] = new JsonObject
            {
                ["Caminho"] = s.Path, ["Nome"] = s.Name, ["Existia"] = s.Existed,
                ["Valor"] = ToJson(s.Data), ["Tipo"] = s.Kind.ToString(),
            };
        return root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    }

    private static object? FromJson(JsonNode? n, RegistryValueKind kind)
    {
        if (n is JsonObject wrapped && wrapped["value"] is JsonArray inner) n = inner;   // jeito do PowerShell 5 em listas
        if (n is null) return null;
        try
        {
            return kind switch
            {
                RegistryValueKind.DWord => unchecked((int)n.GetValue<long>()),
                RegistryValueKind.QWord => n.GetValue<long>(),
                RegistryValueKind.Binary => n is JsonArray a ? a.Select(x => (byte)x!.GetValue<int>()).ToArray() : null,
                RegistryValueKind.MultiString => n is JsonArray a ? a.Select(x => (string?)x ?? "").ToArray() : null,
                _ => n is JsonValue ? n.ToString() : null,
            };
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException) { return null; }
    }

    private static JsonNode? ToJson(object? data) => data switch
    {
        null => null,
        int i => i,
        long l => l,
        string s => s,
        byte[] b => new JsonArray(b.Select(x => (JsonNode?)(int)x).ToArray()),
        string[] m => new JsonArray(m.Select(x => (JsonNode?)x).ToArray()),
        _ => data.ToString(),
    };
}
