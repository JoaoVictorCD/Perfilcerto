using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace PerfilCerto.Core;

/// <summary>Um driver ou BIOS (da ASUS, ou do site de quem fabrica a peça), comparado com o instalado.</summary>
public sealed class DriverItem
{
    public string Category { get; init; } = "";
    public string Title { get; init; } = "";
    public string Version { get; init; } = "";
    public string Date { get; init; } = "";
    public string Url { get; init; } = "";
    public string[] HardwareIds { get; init; } = Array.Empty<string>();
    public string? Installed { get; set; }
    /// <summary>
    /// "nova", "em-dia"; ou, quando não há o que comparar: "sem-peca" (peça de outra versão do modelo,
    /// como Wi-Fi Intel num notebook com Wi-Fi Realtek), "loja" (app que a ASUS manda pela Microsoft
    /// Store, sem número de versão), "nao-detectado" (app da ASUS que não foi encontrado aqui) ou
    /// "sem-comparar" (firmware e o que não informa a versão instalada).
    /// </summary>
    public string Status { get; set; } = "sem-comparar";
    public bool IsBios { get; init; }
    /// <summary>De onde veio: ASUS, NVIDIA ou Intel.</summary>
    public string Source { get; init; } = "ASUS";
    /// <summary>Tamanho do download, quando o site informa ("1.04 GB").</summary>
    public string Size { get; init; } = "";
}

/// <summary>
/// Atualizações de drivers e BIOS. A placa NVIDIA vem do site da NVIDIA (ver VendorDrivers); o
/// resto e a BIOS, da página de suporte da ASUS (a mesma fonte do MyASUS e do G-Helper). Só links
/// oficiais por https; a instalação é do instalador do fabricante.
/// </summary>
public static class DriverUpdates
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromSeconds(30),
        };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("PerfilCerto");
        return c;
    }

    /// <summary>Programas que não são drivers (e que brigam com o PerfilCerto pelo mesmo hardware).</summary>
    private static readonly string[] Skip =
    {
        "Armoury Crate", "MyASUS", "ASUS Smart Display Control", "Aura Wallpaper", "Virtual Pet", "Virtual Assistant",
    };

    /// <summary>Modelo e versão da BIOS: "FX608JHR.312" vira ("FX608JHR", "312").</summary>
    public static (string Model, string Bios) BiosAndModel(string? biosVersion)
    {
        string raw = (biosVersion ?? "").Trim();
        string[] parts = raw.Split('.');
        return parts.Length > 1 ? (parts[0], parts[1]) : (raw, "");
    }

    public static (string Model, string Bios) Current()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        return BiosAndModel(key?.GetValue("BIOSVersion")?.ToString());
    }

    private static bool IsRog()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        return (key?.GetValue("SystemProductName")?.ToString() ?? "").Contains("ROG", StringComparison.OrdinalIgnoreCase);
    }

    public static string BiosUrl(string model, bool rog) =>
        $"https://rog.asus.com/support/webapi/product/GetPDBIOS?website=global&model={Uri.EscapeDataString(model)}" +
        $"&cpu={Uri.EscapeDataString(model)}{(rog ? "&systemCode=rog" : "")}";

    public static string DriversUrl(string model, bool rog) =>
        $"https://rog.asus.com/support/webapi/product/GetPDDrivers?website=global&model={Uri.EscapeDataString(model)}" +
        $"&cpu={Uri.EscapeDataString(model)}&osid=52{(rog ? "&systemCode=rog" : "")}";

    /// <summary>Busca BIOS e drivers e compara com o que está instalado. Lento (rede + inventário).</summary>
    public static async Task<DriverCheck> CheckAsync(CancellationToken ct = default)
    {
        var (model, bios) = Current();
        if (model == "") throw new InvalidOperationException("Não foi possível ler o modelo do notebook na BIOS.");
        bool rog = IsRog();
        var biosTask = FetchAsync(BiosUrl(model, rog), true, ct);
        var driversTask = FetchAsync(DriversUrl(model, rog), false, ct);
        var items = new List<DriverItem>();
        items.AddRange(await biosTask);
        items.AddRange(await driversTask);
        if (items.Count == 0)
            throw new InvalidOperationException($"A ASUS não devolveu drivers para o modelo {model}.");
        string? missing = DriverCheck.MissingFrom(items);
        if (missing is not null) Log.Info($"Drivers: a ASUS não devolveu {missing}");
        var inventory = await Task.Run(BuildInventory, ct);
        foreach (var item in items) Resolve(item, bios, inventory);
        // A placa NVIDIA pelo site da NVIDIA; o mesmo driver da lista da ASUS sai dela.
        var (vendor, nvidiaNote) = await VendorDrivers.CheckAsync(inventory, ct);
        items.RemoveAll(i => VendorDrivers.CoveredBy(i, vendor));
        items.AddRange(vendor);
        var ordered = items.OrderBy(i => i.Status switch { "nova" => 0, "em-dia" => 1, _ => 2 })
                    .ThenBy(i => i.IsBios ? 0 : 1).ThenBy(i => i.Category).ThenBy(i => i.Title).ToList();
        return new DriverCheck(ordered, missing, nvidiaNote);
    }

    private static async Task<List<DriverItem>> FetchAsync(string url, bool bios, CancellationToken ct)
    {
        string json = await Http.GetStringAsync(url, ct);
        var list = Parse(json, bios);
        if (list.Count == 0)                              // a API às vezes devolve vazio: tenta de novo
        {
            json = await Http.GetStringAsync(url + "&tag=" + Random.Shared.Next(10, 99), ct);
            list = Parse(json, bios);
        }
        return list;
    }

    /// <summary>Lê a resposta da ASUS: Result.Obj[] (categorias) com Files[] (arquivos, o mais novo primeiro).</summary>
    public static List<DriverItem> Parse(string json, bool bios)
    {
        var result = new List<DriverItem>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("Result", out var r) || r.ValueKind != JsonValueKind.Object
            || !r.TryGetProperty("Obj", out var groups) || groups.ValueKind != JsonValueKind.Array)
            return result;
        foreach (var g in groups.EnumerateArray())
        {
            string category = Str(g, "Name");
            if (!g.TryGetProperty("Files", out var files) || files.ValueKind != JsonValueKind.Array) continue;
            string previous = "";
            foreach (var f in files.EnumerateArray())
            {
                string title = Str(f, "Title");
                string version = Str(f, "Version").Replace("V", "", StringComparison.OrdinalIgnoreCase).Trim();
                if (title == previous || Skip.Any(s => title.Contains(s, StringComparison.OrdinalIgnoreCase)))
                {
                    previous = title;
                    continue;                              // só a versão mais nova de cada item
                }
                previous = title;
                string url = f.TryGetProperty("DownloadUrl", out var d) && d.ValueKind == JsonValueKind.Object ? Str(d, "Global") : "";
                var ids = new List<string>();
                if (f.TryGetProperty("HardwareInfoList", out var hw) && hw.ValueKind == JsonValueKind.Array)
                    foreach (var h in hw.EnumerateArray())
                        if (h.ValueKind == JsonValueKind.Object && Str(h, "hardwareid") is string id && id != "")
                            ids.Add(CleanupId(id));
                result.Add(new DriverItem
                {
                    Category = category, Title = title, Version = version, Date = Str(f, "ReleaseDate"), Url = url,
                    HardwareIds = ids.ToArray(), IsBios = bios,
                });
            }
        }
        return result;
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static string CleanupId(string id)
    {
        int i = id.IndexOf("&REV_", StringComparison.OrdinalIgnoreCase);
        return i >= 0 ? id[..i] : id;
    }

    public static int Major(string version) => System.Version.TryParse(version, out var v) ? v.Major : -1;

    /// <summary>Compara com o instalado (mesma regra do G-Helper: versões da mesma série principal).</summary>
    public static void Resolve(DriverItem item, string bios, List<LocalDriver> inventory)
    {
        if (item.IsBios)
        {
            if (item.Title.Contains("Firmware", StringComparison.OrdinalIgnoreCase) || item.Title.Contains("MCU", StringComparison.OrdinalIgnoreCase))
                return;                                    // firmware de outros chips: sem como saber o instalado
            item.Installed = bios;
            if (int.TryParse(item.Version, out int available) && int.TryParse(bios, out int installed))
                item.Status = available > installed ? "nova" : "em-dia";
            return;
        }
        // Apps que a ASUS manda pela Microsoft Store vêm sem número ("latest version"): a loja atualiza.
        if (!item.Version.Any(char.IsDigit))
        {
            item.Status = "loja";
            return;
        }
        string? found = null;
        if (item.HardwareIds.Length > 0)
        {
            var matched = inventory.Where(d => item.HardwareIds.Any(id => d.MatchId.Contains(id, StringComparison.OrdinalIgnoreCase))).ToList();
            if (matched.Count == 0)
            {
                item.Status = "sem-peca";                  // a ASUS lista as duas opções de Wi-Fi, Bluetooth...
                return;
            }
            int major = Major(item.Version);
            var pool = matched.Where(d => Major(d.Version) == major).ToList();
            if (pool.Count == 0) pool = matched;
            found = MaxVersion(pool.Select(d => d.Version));
        }
        else
        {
            string key = item.Title.Split(' ')[0];
            if (key.Length >= 3)
                found = MaxVersion(inventory.Where(d => d.IsExtension && Major(d.Version) == Major(item.Version)
                                                        && d.Entry.Contains(key, StringComparison.OrdinalIgnoreCase)).Select(d => d.Version));
        }
        item.Installed = found;
        if (found is null && item.HardwareIds.Length == 0) item.Status = "nao-detectado";
        else if (found is not null && System.Version.TryParse(item.Version, out var a) && System.Version.TryParse(found, out var b))
            item.Status = a > b ? "nova" : "em-dia";
    }

    private static string? MaxVersion(IEnumerable<string> versions)
    {
        System.Version? best = null;
        string? bestText = null;
        foreach (var v in versions)
            if (System.Version.TryParse(v, out var parsed) && (best is null || parsed > best))
            {
                best = parsed;
                bestText = v;
            }
        return bestText;
    }

    /// <summary>Sites oficiais aceitos para baixar (o redirecionamento também tem que terminar num deles).</summary>
    public static readonly string[] OfficialDomains = { "asus.com", "nvidia.com" };

    /// <summary>Só links dos sites oficiais da ASUS e da NVIDIA, por https.</summary>
    public static bool IsOfficialUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
        && OfficialDomains.Any(d => u.Host.Equals(d, StringComparison.OrdinalIgnoreCase)
                                    || u.Host.EndsWith("." + d, StringComparison.OrdinalIgnoreCase));

    // -- inventário dos drivers instalados (CfgMgr32, sem WMI) ----------------------------
    public readonly record struct LocalDriver(string MatchId, string Version, bool IsExtension, string Entry);

    public static List<LocalDriver> BuildInventory()
    {
        var list = new List<LocalDriver>();
        foreach (string deviceId in PresentDeviceIds())
        {
            if (CM_Locate_DevNodeW(out uint dev, deviceId, 0) != 0) continue;
            string? version = PropString(dev, DriverVersionKey);
            if (version is not null)
            {
                string desc = PropString(dev, DeviceDescKey) ?? "";
                foreach (string hwid in PropList(dev, HardwareIdsKey))
                    list.Add(new LocalDriver(hwid, version, false, desc));
            }
            foreach (string entry in PropList(dev, ExtendedConfigIdsKey))
            {
                // <inf>:<id>,<seção>,<data>,<versão>
                int colon = entry.IndexOf(':');
                if (colon < 0) continue;
                string[] parts = entry[(colon + 1)..].Split(',');
                if (parts.Length >= 2 && System.Version.TryParse(parts[^1], out _))
                    list.Add(new LocalDriver(parts[0], parts[^1], true, entry));
            }
        }
        try
        {
            using var asus = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\ASUS");
            if (asus is not null)
                foreach (string name in asus.GetSubKeyNames())
                {
                    using var sub = asus.OpenSubKey(name);
                    if (sub?.GetValue("DisplayVersion") is string v && System.Version.TryParse(v, out _))
                        list.Add(new LocalDriver("", v, true, name));
                }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException) { }
        return list;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DevPropKey
    {
        public Guid Fmtid;
        public uint Pid;
    }

    private static readonly DevPropKey DeviceDescKey = new() { Fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 2 };
    private static readonly DevPropKey HardwareIdsKey = new() { Fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 3 };
    private static readonly DevPropKey DriverVersionKey = new() { Fmtid = new Guid("a8b865dd-2e3d-4094-ad97-e593a70c75d6"), Pid = 3 };
    private static readonly DevPropKey ExtendedConfigIdsKey = new() { Fmtid = new Guid("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), Pid = 15 };

    private static string[] PresentDeviceIds()
    {
        const uint present = 0x100;
        if (CM_Get_Device_ID_List_SizeW(out uint len, null, present) != 0 || len == 0) return Array.Empty<string>();
        var buffer = new char[len];
        if (CM_Get_Device_ID_ListW(null, buffer, len, present) != 0) return Array.Empty<string>();
        return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    private static byte[]? Prop(uint dev, DevPropKey key)
    {
        uint size = 0;
        CM_Get_DevNode_PropertyW(dev, key, out _, null, ref size, 0);
        if (size == 0) return null;
        var buffer = new byte[size];
        return CM_Get_DevNode_PropertyW(dev, key, out _, buffer, ref size, 0) == 0 ? buffer : null;
    }

    private static string? PropString(uint dev, DevPropKey key) =>
        Prop(dev, key) is byte[] b ? Encoding.Unicode.GetString(b).TrimEnd('\0') : null;

    private static string[] PropList(uint dev, DevPropKey key) =>
        Prop(dev, key) is byte[] b ? Encoding.Unicode.GetString(b).Split('\0', StringSplitOptions.RemoveEmptyEntries) : Array.Empty<string>();

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_List_SizeW(out uint len, string? filter, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_ListW(string? filter, char[] buffer, uint len, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);
    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_DevNode_PropertyW(uint devInst, in DevPropKey key, out uint type, byte[]? buffer, ref uint size, uint flags);
}
