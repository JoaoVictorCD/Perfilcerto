using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace PerfilCerto.Core;

/// <summary>
/// O driver da placa NVIDIA direto da NVIDIA (o mesmo serviço da página de drivers e do NVIDIA App),
/// que publica versões para notebook antes da ASUS. O resto (Intel, áudio, rede, chipset, teclado e
/// BIOS) continua pela ASUS: a Intel bloqueia programas que leem a página de download (erro 403) e
/// os outros fabricantes só entregam drivers de notebook pela ASUS.
/// </summary>
public static class VendorDrivers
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

    public const string NvidiaProducts = "https://www.nvidia.com/Download/API/lookupValueSearch.aspx?TypeID=3";

    /// <summary>Windows 10/11 64 bits, inglês (pacote internacional), DCH, só WHQL.</summary>
    public static string NvidiaLookup(int series, int product) =>
        "https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php" +
        $"?func=DriverManualLookup&psid={series}&pfid={product}&osID=57&languageCode=1033&beta=0&isWHQL=1&dch=1" +
        "&upCRD=0&qnf=0&sort1=0&numberOfResults=1";

    /// <summary>Uma placa de vídeo do inventário: nome, versão do driver no Windows e ID de hardware.</summary>
    public readonly record struct Gpu(string Name, string WindowsVersion, string HardwareId);

    /// <summary>As placas de vídeo instaladas, pelo fabricante (VEN_10DE = NVIDIA, VEN_8086 = Intel).</summary>
    public static List<Gpu> Gpus(IEnumerable<DriverUpdates.LocalDriver> inventory, string vendorId) =>
        inventory.Where(d => !d.IsExtension && d.MatchId.StartsWith($@"PCI\VEN_{vendorId}&DEV_", StringComparison.OrdinalIgnoreCase)
                             && !d.MatchId.Contains("&SUBSYS_", StringComparison.OrdinalIgnoreCase)
                             && (d.Entry.Contains("Graphics", StringComparison.OrdinalIgnoreCase)
                                 || d.Entry.Contains("GPU", StringComparison.Ordinal)))
                 .Select(d => new Gpu(d.Entry, d.Version, d.MatchId))
                 .DistinctBy(g => g.Name).ToList();

    /// <summary>Busca o driver de cada placa NVIDIA. Se o site falhar, fica a versão da ASUS.</summary>
    public static async Task<List<DriverItem>> CheckAsync(List<DriverUpdates.LocalDriver> inventory, CancellationToken ct)
    {
        var tasks = new List<Task<DriverItem?>>();
        foreach (var gpu in Gpus(inventory, "10DE")) tasks.Add(Safe("NVIDIA", () => NvidiaAsync(gpu, ct)));
        var found = await Task.WhenAll(tasks);
        return found.Where(i => i is not null).Select(i => i!).ToList();
    }

    private static async Task<DriverItem?> Safe(string vendor, Func<Task<DriverItem?>> check)
    {
        try { return await check(); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException
                                     or System.Xml.XmlException or InvalidOperationException or FormatException)
        {
            Log.Info($"Drivers: o site da {vendor} não respondeu ({ex.Message}); fica a versão da ASUS");
            return null;
        }
    }

    // -- NVIDIA ---------------------------------------------------------------------
    private static async Task<DriverItem?> NvidiaAsync(Gpu gpu, CancellationToken ct)
    {
        string xml = await Http.GetStringAsync(NvidiaProducts, ct);
        if (NvidiaProduct(xml, gpu.Name) is not (int series, int product))
        {
            Log.Info($"Drivers: a NVIDIA não lista \"{gpu.Name}\"; fica a versão da ASUS");
            return null;
        }
        string json = await Http.GetStringAsync(NvidiaLookup(series, product), ct);
        var item = ParseNvidia(json, gpu.Name);
        if (item is null) return null;
        item.Installed = NvidiaVersion(gpu.WindowsVersion);
        item.Status = Compare(item.Version, item.Installed);
        return item;
    }

    /// <summary>Série e produto da placa na lista da NVIDIA (o nome tem que bater exatamente).</summary>
    public static (int Series, int Product)? NvidiaProduct(string xml, string name)
    {
        var doc = XDocument.Parse(xml);
        foreach (var e in doc.Descendants("LookupValue"))
            if (string.Equals((string?)e.Element("Name"), name.Trim(), StringComparison.OrdinalIgnoreCase)
                && int.TryParse((string?)e.Attribute("ParentID"), out int series)
                && int.TryParse((string?)e.Element("Value"), out int product))
                return (series, product);
        return null;
    }

    public static DriverItem? ParseNvidia(string json, string gpuName)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("IDS", out var ids) || ids.ValueKind != JsonValueKind.Array || ids.GetArrayLength() == 0)
            return null;
        var info = ids[0].GetProperty("downloadInfo");
        string version = Str(info, "Version");
        string url = Str(info, "DownloadURL");
        if (version == "" || url == "") return null;
        string name = Uri.UnescapeDataString(Str(info, "Name"));
        return new DriverItem
        {
            Category = "Placa de vídeo", Source = "NVIDIA", Version = version, Url = url,
            Title = $"{(name == "" ? "Driver NVIDIA" : name)} ({gpuName.Replace("NVIDIA ", "")})",
            Date = NvidiaDate(Str(info, "ReleaseDateTime")), Size = Str(info, "DownloadURLFileSize"),
        };
    }

    /// <summary>"Tue Dec 01, 2026" vira "2026/12/01" (o formato das datas da ASUS).</summary>
    public static string NvidiaDate(string raw) =>
        DateTime.TryParseExact(raw, "ddd MMM dd, yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture) : raw;

    /// <summary>
    /// A versão do Windows vira a da NVIDIA: 32.0.16.2147 → 621.47 (os últimos cinco dígitos
    /// juntando os dois últimos campos).
    /// </summary>
    public static string? NvidiaVersion(string windowsVersion)
    {
        var parts = windowsVersion.Split('.');
        if (parts.Length != 4) return null;
        string digits = parts[2] + parts[3].PadLeft(4, '0');
        if (digits.Length < 5) return null;
        string last = digits[^5..];
        return $"{int.Parse(last[..3], CultureInfo.InvariantCulture)}.{last[3..]}";
    }

    // -- comum ----------------------------------------------------------------------
    private static string Compare(string available, string? installed) =>
        installed is not null && Version.TryParse(available, out var a) && Version.TryParse(installed, out var b)
            ? (a > b ? "nova" : "em-dia") : "nao-detectado";

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    /// <summary>Tira da lista da ASUS o driver da placa que veio do site do fabricante (sem item repetido).</summary>
    public static bool CoveredBy(DriverItem asusItem, IEnumerable<DriverItem> vendorItems) =>
        !asusItem.IsBios && vendorItems.Any(v =>
            asusItem.Title.Contains(v.Source, StringComparison.OrdinalIgnoreCase)
            && (asusItem.Title.Contains("Graphic", StringComparison.OrdinalIgnoreCase)
                || asusItem.Title.Contains("VGA", StringComparison.OrdinalIgnoreCase)
                || asusItem.Category.Contains("VGA", StringComparison.OrdinalIgnoreCase)
                || asusItem.Category.Contains("Graphic", StringComparison.OrdinalIgnoreCase)));
}
