using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Management;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

using PerfilCerto.Hardware;

namespace PerfilCerto.Core;

/// <summary>
/// Instala os drivers novos (da ASUS, NVIDIA ou Intel), um de cada vez, na ordem recomendada (chipset primeiro,
/// utilitários por último). Baixa o pacote oficial, extrai e roda o instalador do próprio
/// fabricante, esperando ele (e o que ele abrir) terminar antes de ir para o próximo.
/// Pacotes que são só driver (arquivos .inf) vão pelo pnputil do Windows. A BIOS nunca entra.
/// </summary>
public static class DriverInstaller
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(30) };

    /// <summary>Ordem de instalação: a mesma ideia do MyASUS (base do sistema antes do resto).</summary>
    public static int Rank(DriverItem d)
    {
        string t = (d.Category + " " + d.Title).ToLowerInvariant();
        if (t.Contains("chipset")) return 0;
        if (t.Contains("management engine") || t.Contains("serial io") || t.Contains("dynamic tuning")
            || t.Contains("gna") || t.Contains("rapid storage") || t.Contains("storage")) return 1;
        if (t.Contains("graphic") || t.Contains("vga") || t.Contains("placa de vídeo")) return 2;
        if (t.Contains("audio")) return 3;
        if (t.Contains("network") || t.Contains("lan") || t.Contains("wireless") || t.Contains("wlan")
            || t.Contains("bluetooth")) return 4;
        if (t.Contains("card reader") || t.Contains("pointing") || t.Contains("touchpad") || t.Contains("input")) return 5;
        if (t.Contains("atk") || t.Contains("system control interface")) return 6;
        if (t.Contains("software") || t.Contains("utility")) return 8;
        return 7;
    }

    /// <summary>O que "Atualizar tudo" instala: só drivers com versão nova, nunca BIOS ou firmware.</summary>
    public static List<DriverItem> Plan(IEnumerable<DriverItem> items) =>
        items.Where(d => d.Status == "nova" && !d.IsBios && DriverUpdates.IsOfficialUrl(d.Url))
             .OrderBy(Rank).ThenBy(d => d.Title).ToList();

    /// <summary>Ponto de restauração do Windows antes de mexer nos drivers. false = não foi possível
    /// (Restauração do Sistema desligada, ou o Windows já criou um nas últimas 24 h).</summary>
    public static bool CreateRestorePoint(out string message)
    {
        try
        {
            using var cls = new ManagementClass(new ManagementScope(@"\\.\root\default"), new ManagementPath("SystemRestore"), null);
            var result = cls.InvokeMethod("CreateRestorePoint", new object[] { "PerfilCerto: antes de atualizar drivers", 10, 100 });
            uint code = Convert.ToUInt32(result);
            message = code == 0 ? "Ponto de restauração criado." : $"O Windows não criou o ponto de restauração (código {code}).";
            return code == 0;
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        {
            message = $"O Windows não criou o ponto de restauração ({ex.Message.Trim()}).";
            return false;
        }
    }

    /// <summary>Baixa, extrai e instala um driver. Devolve o resumo; lança exceção se falhar.</summary>
    public static async Task<string> InstallAsync(DriverItem d, Action<string> status, CancellationToken ct)
    {
        if (!TestedModel.WritesAllowed) throw new InvalidOperationException(TestedModel.BlockedText);
        if (d.IsBios) throw new InvalidOperationException("A BIOS é atualizada à mão.");
        if (!DriverUpdates.IsOfficialUrl(d.Url)) throw new InvalidOperationException("Link fora dos sites oficiais (ASUS, NVIDIA, Intel).");
        string dir = Path.Combine(Paths.DataDir, "drivers", Safe($"{d.Title}_{d.Version}"));
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        Directory.CreateDirectory(dir);
        string name = Safe(Path.GetFileName(new Uri(d.Url).LocalPath));
        if (name == "") name = "pacote.zip";
        string file = Path.Combine(dir, name);

        await Download(d.Url, file, pct => status($"baixando {pct}%"), ct);

        string root = dir;
        if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            status("extraindo");
            root = Path.Combine(dir, "pacote");
            await Task.Run(() => ExtractSafe(file, root), ct);
        }
        var (exe, args, kind) = FindInstaller(root, file);
        if (exe is null) throw new InvalidOperationException("O pacote não tem instalador nem arquivos de driver (.inf).");
        status(kind == "pnputil" ? "instalando o driver pelo Windows" : $"instalando: siga o instalador da {d.Source} na tela");
        Log.Info($"Drivers: instalando {d.Title} {d.Version} ({kind}: {Path.GetFileName(exe)} {args})");
        int code = await Task.Run(() => RunAndWait(exe, args, Path.GetDirectoryName(exe)!), ct);
        bool reboot = code is 3010 or 1641;
        bool ok = code is 0 or 3010 or 1641 || (kind == "pnputil" && code == 259);   // 259: nada novo para aplicar
        Log.Info($"Drivers: {d.Title} terminou com código {code}");
        if (!ok) throw new InvalidOperationException($"o instalador terminou com o código {code}");
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return reboot ? "instalado (pede reinício)" : "instalado";
    }

    private static string Safe(string s)
    {
        var bad = Path.GetInvalidFileNameChars();
        string clean = new string(s.Select(c => bad.Contains(c) || c == ' ' ? '_' : c).ToArray());
        return clean.Length > 80 ? clean[..80] : clean;
    }

    private static async Task Download(string url, string file, Action<int> progress, CancellationToken ct)
    {
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        // O redirecionamento também precisa terminar num servidor oficial.
        if (resp.RequestMessage?.RequestUri is Uri final && !DriverUpdates.IsOfficialUrl(final.ToString()))
            throw new InvalidOperationException($"O download foi redirecionado para fora dos sites oficiais ({final.Host}).");
        long total = resp.Content.Headers.ContentLength ?? 0;
        await using var input = await resp.Content.ReadAsStreamAsync(ct);
        await using var output = File.Create(file);
        var buffer = new byte[1 << 16];
        long done = 0;
        int last = -1;
        int n;
        while ((n = await input.ReadAsync(buffer, ct)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, n), ct);
            done += n;
            int pct = total > 0 ? (int)(100 * done / total) : 0;
            if (pct != last)
            {
                last = pct;
                progress(pct);
            }
        }
    }

    /// <summary>Extrai sem deixar nenhum arquivo sair da pasta de destino (zip slip).</summary>
    public static void ExtractSafe(string zip, string dest)
    {
        string root = Path.GetFullPath(dest) + Path.DirectorySeparatorChar;
        using var archive = ZipFile.OpenRead(zip);
        foreach (var entry in archive.Entries)
        {
            string target = Path.GetFullPath(Path.Combine(root, entry.FullName));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Pacote com caminho inválido: {entry.FullName}");
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(target);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }
    }

    /// <summary>Instalador do fabricante (AsusSetup/Setup), um .exe ou .msi único, ou os .inf pelo pnputil.</summary>
    public static (string? Exe, string Args, string Kind) FindInstaller(string root, string downloaded)
    {
        if (downloaded.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(downloaded))
            return (downloaded, "", "instalador");
        if (downloaded.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) && File.Exists(downloaded))
            return ("msiexec.exe", $"/i \"{downloaded}\"", "msi");
        if (!Directory.Exists(root)) return (null, "", "");
        // O instalador fica na raiz do pacote ou numa única pasta dentro dela.
        var dirs = new List<string> { root };
        var subs = Directory.GetDirectories(root);
        if (subs.Length == 1 && Directory.GetFiles(root).Length == 0) dirs.Insert(0, subs[0]);
        foreach (string dir in dirs)
        {
            foreach (string preferred in new[] { "AsusSetup.exe", "Setup.exe", "Install.exe", "Installer.exe" })
            {
                string path = Path.Combine(dir, preferred);
                if (File.Exists(path)) return (path, "", "instalador");
            }
            var exes = Directory.GetFiles(dir, "*.exe");
            if (exes.Length == 1) return (exes[0], "", "instalador");
            var msis = Directory.GetFiles(dir, "*.msi");
            if (msis.Length == 1) return ("msiexec.exe", $"/i \"{msis[0]}\"", "msi");
        }
        if (Directory.GetFiles(root, "*.inf", SearchOption.AllDirectories).Length > 0)
            return ("pnputil.exe", $"/add-driver \"{Path.Combine(root, "*.inf")}\" /subdirs /install", "pnputil");
        return (null, "", "");
    }

    /// <summary>Roda e espera o instalador E tudo que ele abrir (muitos instaladores da ASUS abrem outro
    /// e fecham na hora): um Job do Windows acompanha a árvore de processos.</summary>
    private static int RunAndWait(string exe, string args, string workDir)
    {
        IntPtr job = CreateJobObjectW(IntPtr.Zero, null);
        try
        {
            // Sem administrador (janela normal), o Windows pede a confirmação para o instalador; o processo
            // dele, com administrador, não entra no Job, então só ele é acompanhado.
            bool admin = Elevation.IsAdmin;
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = !admin, WorkingDirectory = workDir };
            if (!admin) psi.Verb = "runas";
            Process p;
            try
            {
                p = Process.Start(psi) ?? throw new InvalidOperationException($"Não foi possível abrir {exe}.");
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                throw new InvalidOperationException("A instalação foi cancelada na confirmação de administrador.");
            }
            using var owned = p;
            bool tracked = admin && job != IntPtr.Zero && AssignProcessToJobObject(job, p.Handle);
            p.WaitForExit();
            int code = p.ExitCode;
            if (tracked)
                while (ActiveProcesses(job) > 0) Thread.Sleep(1000);
            return code;
        }
        finally
        {
            if (job != IntPtr.Zero) CloseHandle(job);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicAccounting
    {
        public long TotalUserTime, TotalKernelTime, ThisPeriodTotalUserTime, ThisPeriodTotalKernelTime;
        public uint TotalPageFaultCount, TotalProcesses, ActiveProcesses, TotalTerminatedProcesses;
    }

    private static uint ActiveProcesses(IntPtr job) =>
        QueryInformationJobObject(job, 1, out BasicAccounting info, (uint)Marshal.SizeOf<BasicAccounting>(), IntPtr.Zero)
            ? info.ActiveProcesses : 0;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObjectW(IntPtr attributes, string? name);
    [DllImport("kernel32.dll")]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll")]
    private static extern bool QueryInformationJobObject(IntPtr job, int infoClass, out BasicAccounting info, uint size, IntPtr returned);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
