using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PerfilCerto.Core;

/// <summary>Uma versão nova encontrada nas Releases do GitHub.</summary>
public sealed record UpdateInfo(string Version, string Tag, long ExeAssetId, long? ShaAssetId, long SizeBytes, string Url);

/// <summary>
/// Atualização automática pela página de Releases do GitHub.
///
/// Enquanto o repositório for privado, o GitHub só mostra as Releases para quem
/// tem acesso. Por isso o PerfilCerto usa uma chave de leitura (token) que o
/// próprio usuário cria e cola na aba Sobre. A chave fica só neste PC,
/// criptografada pelo Windows (DPAPI, presa à conta do usuário), e nunca vai
/// dentro do .exe. Se o repositório virar público, a chave deixa de ser
/// necessária e nada mais muda.
///
/// Segurança do download: só por HTTPS, do próprio GitHub, e o .exe só é
/// instalado se o SHA-256 bater com o publicado na mesma versão. Nada é baixado
/// sem o usuário clicar em "Atualizar".
/// </summary>
public static class Updater
{
    public const string Repo = "JoaoVictorCD/Perfilcerto";
    public const string ExeAsset = "PerfilCerto-v1.exe";
    public const string TagPrefix = "v1.";
    private static string TokenFile => Path.Combine(Paths.DataDir, "github-chave.bin");

    // -- chave de leitura ------------------------------------------------------------
    public static bool HasToken => File.Exists(TokenFile);

    public static void SaveToken(string token)
    {
        token = token.Trim();
        if (token.Length == 0) { DeleteToken(); return; }
        byte[] data = ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(TokenFile, data);
    }

    public static void DeleteToken()
    {
        if (File.Exists(TokenFile)) File.Delete(TokenFile);
    }

    private static string? LoadToken()
    {
        try
        {
            return File.Exists(TokenFile)
                ? Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(TokenFile), null, DataProtectionScope.CurrentUser))
                : null;
        }
        catch (CryptographicException) { return null; }   // chave de outra conta do Windows
    }

    private static HttpClient Client()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("PerfilCerto", "1.0"));
        c.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        string? token = LoadToken();
        if (token is not null)
            c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return c;
    }

    // -- versões -------------------------------------------------------------------
    /// <summary>Compara versões como "1.0.0-alpha.2" (positivo = a é mais nova).
    /// Uma versão sem sufixo é mais nova que as "-alpha"/"-beta" do mesmo número.</summary>
    public static int Compare(string a, string b)
    {
        static (int[] Nums, string[] Pre) Parse(string v)
        {
            v = v.TrimStart('v', 'V').Split('+')[0];
            string[] parts = v.Split('-', 2);
            int[] nums = parts[0].Split('.').Select(x => int.TryParse(x, out int n) ? n : 0).ToArray();
            return (nums, parts.Length > 1 ? parts[1].Split('.') : Array.Empty<string>());
        }
        var (na, pa) = Parse(a);
        var (nb, pb) = Parse(b);
        for (int i = 0; i < Math.Max(na.Length, nb.Length); i++)
        {
            int x = i < na.Length ? na[i] : 0, y = i < nb.Length ? nb[i] : 0;
            if (x != y) return x.CompareTo(y);
        }
        if (pa.Length == 0 || pb.Length == 0) return pb.Length.CompareTo(pa.Length);
        for (int i = 0; i < Math.Min(pa.Length, pb.Length); i++)
        {
            bool ia = int.TryParse(pa[i], out int xa), ib = int.TryParse(pb[i], out int xb);
            int c = ia && ib ? xa.CompareTo(xb) : string.CompareOrdinal(pa[i], pb[i]);
            if (c != 0) return c;
        }
        return pa.Length.CompareTo(pb.Length);
    }

    /// <summary>A versão mais nova da v1 nas Releases, se for mais nova que a atual. Lança
    /// HttpRequestException com a explicação quando não dá para consultar.</summary>
    public static async Task<UpdateInfo?> CheckAsync(string current, CancellationToken ct = default)
    {
        using var c = Client();
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var resp = await c.GetAsync($"https://api.github.com/repos/{Repo}/releases?per_page=30", ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            throw new HttpRequestException(HasToken
                ? "O GitHub não aceitou a chave (vencida, apagada ou sem acesso ao repositório)."
                : "O repositório é privado: cole uma chave de leitura do GitHub para receber atualizações.");
        if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            throw new HttpRequestException("A chave do GitHub é inválida ou venceu. Crie outra e cole de novo.");
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        UpdateInfo? best = null;
        foreach (var rel in doc.RootElement.EnumerateArray())
        {
            string tag = rel.GetProperty("tag_name").GetString() ?? "";
            if (!tag.StartsWith(TagPrefix, StringComparison.OrdinalIgnoreCase) || rel.GetProperty("draft").GetBoolean())
                continue;
            long? exeId = null, shaId = null;
            long size = 0;
            foreach (var asset in rel.GetProperty("assets").EnumerateArray())
            {
                string name = asset.GetProperty("name").GetString() ?? "";
                if (name.Equals(ExeAsset, StringComparison.OrdinalIgnoreCase))
                {
                    exeId = asset.GetProperty("id").GetInt64();
                    size = asset.GetProperty("size").GetInt64();
                }
                else if (name.Equals(ExeAsset + ".sha256.txt", StringComparison.OrdinalIgnoreCase))
                    shaId = asset.GetProperty("id").GetInt64();
            }
            if (exeId is null) continue;
            string version = tag.TrimStart('v', 'V');
            if (best is null || Compare(version, best.Version) > 0)
                best = new UpdateInfo(version, tag, exeId.Value, shaId, size, rel.GetProperty("html_url").GetString() ?? "");
        }
        return best is not null && Compare(best.Version, current) > 0 ? best : null;
    }

    /// <summary>Falha de rede (sem internet, Wi-Fi reconectando, tempo esgotado), que vale tentar de novo.</summary>
    public static bool IsNetwork(Exception ex) =>
        !Files.IsDiskFull(ex) && ex is TaskCanceledException or IOException
        || ex is HttpRequestException { StatusCode: null } h && h.InnerException is System.Net.Sockets.SocketException or IOException or null;

    /// <summary>A falha em palavras para a janela.</summary>
    public static string Explain(Exception ex) => ex switch
    {
        HttpRequestException { InnerException: System.Net.Sockets.SocketException } =>
            "Sem conexão com a internet (o GitHub não foi encontrado). Confira o Wi-Fi e tente de novo.",
        TaskCanceledException => "O GitHub demorou demais para responder. Tente de novo em alguns minutos.",
        _ => ex.Message,
    };

    private static async Task DownloadAsset(HttpClient c, long id, Stream to, IProgress<double>? progress, long total, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/releases/assets/{id}");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
        // O GitHub redireciona para o armazenamento dele; o HttpClient não repassa a chave no redirecionamento.
        using var resp = await c.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        await using var s = await resp.Content.ReadAsStreamAsync(ct);
        await CopyAsync(s, to, n => { if (total > 0) progress?.Report((double)n / total); }, StallLimit, ct);
    }

    /// <summary>O HttpClient só limita a espera até a resposta começar; depois dela, o limite é este.</summary>
    private static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(60);

    /// <summary>Copia aos poucos e desiste se passar do limite sem chegar nada (conexão parada no meio).</summary>
    public static async Task CopyAsync(Stream from, Stream to, Action<long> copied, TimeSpan stall, CancellationToken ct)
    {
        var buf = new byte[81920];
        long total = 0;
        while (true)
        {
            int n;
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                limit.CancelAfter(stall);
                try { n = await from.ReadAsync(buf, limit.Token); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new IOException("O download parou no meio (a internet parou de responder).");
                }
            }
            if (n == 0) return;
            await to.WriteAsync(buf.AsMemory(0, n), ct);
            copied(total += n);
        }
    }

    /// <summary>
    /// Baixa o .exe novo direto para o disco e confere o SHA-256. Fica ao lado do .exe em uso: em Arquivos de
    /// Programas ninguém sem administrador troca o arquivo entre a conferência e a instalação, e ele já nasce
    /// com a permissão da pasta. Devolve o caminho do arquivo baixado.
    /// </summary>
    public static async Task<string> DownloadAsync(UpdateInfo info, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (info.ShaAssetId is null)
            throw new InvalidOperationException("Esta versão não publicou o SHA-256: por segurança, não será instalada.");
        string path = (CurrentExe() ?? throw new InvalidOperationException("Só dá para atualizar o PerfilCerto-v1.exe publicado.")) + ".novo";
        using var c = Client();
        using var shaFile = new MemoryStream();
        await DownloadAsset(c, info.ShaAssetId.Value, shaFile, null, 0, ct);
        string expected = ExtractHash(shaFile.ToArray());
        try
        {
            await using var file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
            await DownloadAsset(c, info.ExeAssetId, file, progress, info.SizeBytes, ct);
            file.Flush(flushToDisk: true);
            file.Position = 0;
            string actual = Convert.ToHexString(await SHA256.HashDataAsync(file, ct));
            if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("O arquivo baixado não confere com o SHA-256 publicado: a atualização foi cancelada.");
        }
        catch
        {
            DeleteQuietly(path);
            throw;
        }
        return path;
    }

    private static void DeleteQuietly(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // só sobra: a próxima abertura tenta de novo
    }

    /// <summary>Baixa e confere, tentando de novo duas vezes se a rede cair (espera 10 s entre as tentativas).</summary>
    public static async Task<string> DownloadWithRetryAsync(UpdateInfo info, IProgress<double>? progress = null)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await DownloadAsync(info, progress);
            }
            catch (Exception ex) when (attempt < 3 && IsNetwork(ex))
            {
                Log.Info($"Download falhou ({ex.Message}); tentando de novo em 10 s ({attempt} de 3)");
                progress?.Report(0);
                await Task.Delay(TimeSpan.FromSeconds(10));
            }
        }
    }

    /// <summary>Os 64 dígitos hexadecimais do arquivo .sha256.txt (aceita UTF-8 ou UTF-16, com ou sem BOM).</summary>
    public static string ExtractHash(byte[] file)
    {
        string text = file.Length >= 2 && file[0] == 0xFF && file[1] == 0xFE
            ? Encoding.Unicode.GetString(file, 2, file.Length - 2)
            : Encoding.UTF8.GetString(file);
        var hex = new StringBuilder();
        foreach (char ch in text)
        {
            if (Uri.IsHexDigit(ch)) hex.Append(ch);
            else if (hex.Length > 0 && hex.Length < 64) hex.Clear();
            if (hex.Length == 64) break;
        }
        if (hex.Length != 64) throw new InvalidOperationException("O arquivo de SHA-256 da versão nova está ilegível.");
        return hex.ToString().ToUpperInvariant();
    }

    /// <summary>O .exe em execução, se o programa estiver rodando como o .exe publicado.</summary>
    public static string? CurrentExe()
    {
        string? path = Environment.ProcessPath;
        return path is not null && Path.GetFileName(path).StartsWith("PerfilCerto", StringComparison.OrdinalIgnoreCase)
               && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? path : null;
    }

    /// <summary>Troca o .exe em execução pelo baixado (o Windows deixa renomear um .exe aberto).
    /// Quem chama deve, em seguida, abrir o novo e fechar este.</summary>
    public static string Install(string downloaded)
    {
        string exe = CurrentExe() ?? throw new InvalidOperationException("Só dá para atualizar o PerfilCerto-v1.exe publicado.");
        string old = exe + ".old";
        if (File.Exists(old))
        {
            // Um .old ainda aberto (um processo antigo que não fechou) não deixa apagar, mas deixa renomear
            try { File.Delete(old); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                File.Move(old, $"{exe}.old-{DateTime.Now:yyyyMMddHHmmss}");
            }
        }
        File.Move(exe, old);
        try
        {
            File.Move(downloaded, exe);
        }
        catch
        {
            File.Move(old, exe);          // volta como estava
            throw;
        }
        return exe;
    }

    /// <summary>Na abertura: apaga o .exe antigo que ficou da atualização.</summary>
    public static void CleanupOld()
    {
        string? exe = CurrentExe();
        if (exe is null) return;
        string? dir = Path.GetDirectoryName(exe);
        if (dir is null) return;
        foreach (string old in Directory.GetFiles(dir, Path.GetFileName(exe) + ".old*")) DeleteQuietly(old);
        DeleteQuietly(exe + ".novo");           // download interrompido (o que está em andamento não deixa apagar)
    }

    private const int CancelledByUser = 1223;       // ERROR_CANCELLED: a pessoa recusou num aviso do Windows

    /// <summary>Abre a versão nova. Um .exe que acabou de chegar pode estar preso por um instante (o antivírus
    /// lendo, por exemplo): tenta 3 vezes. Se não abrir, lança o erro do Windows.</summary>
    public static async Task StartNewAsync(string exe, Action<string>? start = null, Func<TimeSpan, Task>? wait = null)
    {
        start ??= path => Process.Start(new ProcessStartInfo(path, "--atualizado") { UseShellExecute = true })?.Dispose();
        wait ??= Task.Delay;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                start(exe);
                return;
            }
            catch (Win32Exception ex) when (attempt < 3 && ex.NativeErrorCode != CancelledByUser)
            {
                Log.Info($"A versão nova não abriu ({WindowsReason(ex)}); tentando de novo ({attempt} de 3)");
                await wait(TimeSpan.FromSeconds(attempt));
            }
        }
    }

    /// <summary>A ordem de passar a vez: soltar tudo, abrir a versão nova, limpar e sair. O erro de um passo vai para
    /// o log e não impede os seguintes; <paramref name="exit"/> roda sempre.</summary>
    public static async Task HandOverAsync(Action[] release, Func<Task> open, Action<Exception> notOpened,
                                           Action[] cleanup, Action exit)
    {
        try
        {
            RunAll(release);
            try { await open(); }
            catch (Exception ex)                  // borda: qualquer erro vira aviso, e o programa fecha
            {
                Log.Error("A versão nova foi instalada, mas não abriu", ex);
                notOpened(ex);
            }
            RunAll(cleanup);
        }
        finally { exit(); }
    }

    private static void RunAll(Action[] steps)
    {
        foreach (var step in steps)
        {
            try { step(); }
            catch (Exception ex) { Log.Error("Atualização: erro ao fechar a versão antiga", ex); }   // o Windows solta ao sair
        }
    }

    /// <summary>Só o texto do Windows: o do .NET vem com uma frase longa em inglês na frente.</summary>
    private static string WindowsReason(Win32Exception ex) => $"{new Win32Exception(ex.NativeErrorCode).Message} (código {ex.NativeErrorCode})";

    /// <summary>A versão nova já está no lugar, mas não abriu: o que dizer antes de este programa fechar.</summary>
    public static string NotOpenedText(string version, string exe, Exception ex, bool barClosed) =>
        $"A versão {version} foi instalada, mas não abriu: {(ex is Win32Exception w ? WindowsReason(w) : ex.Message)}\n\n" +
        $"Abra o PerfilCerto de novo pelo atalho de sempre ou por este arquivo:\n{exe}\n\n" +
        (barClosed ? "A barra no estilo do Mac foi fechada e volta quando ele abrir.\n\n" : "") +
        $"Se ele não abrir, baixe a versão mais nova em https://github.com/{Repo}/releases. O erro ficou no perfilcerto.log.";
}
