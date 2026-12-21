using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace PerfilCerto.Core;

/// <summary>
/// Drivers das placas de vídeo direto do site de quem fabrica a peça, que publica versões para
/// notebook mais novas que as da ASUS: NVIDIA (o mesmo serviço da página de drivers e do NVIDIA App)
/// e Intel (a página de download do driver gráfico). O resto do notebook (áudio, rede, chipset,
/// teclado, BIOS) continua pela ASUS: esses fabricantes só entregam drivers de notebook por ela.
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
        // A página da Intel recusa pedidos sem um navegador reconhecível no cabeçalho.
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) PerfilCerto/1.0");
        return c;
    }

    public const string NvidiaProducts = "https://www.nvidia.com/Download/API/lookupValueSearch.aspx?TypeID=3";
    public const string IntelLegacyPage = "https://www.intel.com/content/www/us/en/download/864990/intel-11th-14th-gen-processor-graphics-windows.html";
    public const string IntelArcPage = "https://www.intel.com/content/www/us/en/download/785597/intel-arc-iris-xe-graphics-windows.html";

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

    /// <summary>Busca as duas fontes. Uma que falhar não derruba a outra (nem a lista da ASUS).</summary>
    public static async Task<List<DriverItem>> CheckAsync(List<DriverUpdates.LocalDriver> inventory, CancellationToken ct)
    {
        var tasks = new List<Task<DriverItem?>>();
        foreach (var gpu in Gpus(inventory, "10DE")) tasks.Add(Safe("NVIDIA", () => NvidiaAsync(gpu, ct)));
        foreach (var gpu in Gpus(inventory, "8086")) tasks.Add(Safe("Intel", () => IntelAsync(gpu, ct)));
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

    // -- Intel ----------------------------------------------------------------------
    private static async Task<DriverItem?> IntelAsync(Gpu gpu, CancellationToken ct)
    {
        // 11ª a 14ª geração (UHD, Iris Xe) ficaram no pacote "legado"; Arc e Core Ultra no principal.
        bool arc = gpu.Name.Contains("Arc", StringComparison.OrdinalIgnoreCase);
        string page = arc ? IntelArcPage : IntelLegacyPage;
        string html = await Http.GetStringAsync(page, ct);
        var item = ParseIntel(html, gpu.Name);
        if (item is null)
        {
            Log.Info("Drivers: a página da Intel mudou e o link do driver não foi achado; fica a versão da ASUS");
            return null;
        }
        item.Installed = gpu.WindowsVersion;
        item.Status = Compare(item.Version, item.Installed);
        return item;
    }

    private static readonly Regex IntelExe = new(@"https://downloadmirror\.intel\.com/\d+/gfx_win_101\.(\d+)\.exe", RegexOptions.IgnoreCase);
    private static readonly Regex IntelDate = new(@"""(?:releaseDate|dateModified|datePublished)""\s*:\s*""(\d{4})-(\d{2})-(\d{2})", RegexOptions.IgnoreCase);

    /// <summary>O link do instalador na página de download; a versão sai do nome (gfx_win_101.7095 → 32.0.101.7095).</summary>
    public static DriverItem? ParseIntel(string html, string gpuName)
    {
        var best = IntelExe.Matches(html).Select(m => (Url: m.Value, Build: int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)))
                           .OrderByDescending(m => m.Build).FirstOrDefault();
        if (best.Url is null) return null;
        var date = IntelDate.Match(html);
        return new DriverItem
        {
            Category = "Placa de vídeo", Source = "Intel", Version = $"32.0.101.{best.Build}", Url = best.Url,
            Title = $"Driver gráfico Intel ({gpuName.Replace("Intel(R) ", "")})",
            Date = date.Success ? $"{date.Groups[1].Value}/{date.Groups[2].Value}/{date.Groups[3].Value}" : "",
        };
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
