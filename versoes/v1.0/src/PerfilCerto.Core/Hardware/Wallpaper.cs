using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32;
using PerfilCerto.Core;

namespace PerfilCerto.Hardware;

/// <summary>
/// Papel de parede da área de trabalho e imagem da tela de bloqueio, como o instalador do MacShell
/// fazia: a imagem é copiada para %LOCALAPPDATA%\MacShell (continua valendo se a original sumir) e o
/// valor de antes fica no backup.json, para "voltar ao anterior".
/// </summary>
public static class Wallpaper
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SystemParametersInfo(int action, int param, string value, int flags);

    private const int SetDeskWallpaper = 20, UpdateIniAndBroadcast = 3;
    private const string Prefix = "papel-de-parede-";

    public static readonly string[] Extensions = { ".jpg", ".jpeg", ".png", ".bmp" };

    public static string? Current
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
            return key?.GetValue("WallPaper") as string;
        }
    }

    public static bool CanRestore => WindowsTweaks.CanUndo(WindowsTweaks.WallpaperValues);

    /// <summary>Aplica na área de trabalho (preenchendo a tela) e na tela de bloqueio. Devolve um aviso ou null.</summary>
    public static async Task<string?> ApplyAsync(string source)
    {
        if (!Extensions.Contains(Path.GetExtension(source).ToLowerInvariant()))
            return "Escolha uma imagem JPG, PNG ou BMP.";
        foreach (var v in WindowsTweaks.WallpaperValues) WindowsTweaks.Remember(v);
        string folder = Directory.CreateDirectory(MacShellHost.DataFolder).FullName;
        // Nome novo a cada troca: o Windows guarda a imagem anterior em cache pelo nome
        string dest = Path.Combine(folder, Prefix + DateTime.Now.ToString("yyyyMMdd-HHmmss") + Path.GetExtension(source).ToLowerInvariant());
        File.Copy(source, dest, overwrite: true);
        foreach (string old in OldCopies(Directory.GetFiles(folder, Prefix + "*"), dest, ImageBefore(WindowsTweaks.LoadBackup())))
            try { File.Delete(old); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        using (var key = Registry.CurrentUser.CreateSubKey(@"Control Panel\Desktop", writable: true))
        {
            key.SetValue("WallpaperStyle", "10");      // preencher
            key.SetValue("TileWallpaper", "0");
        }
        if (!SystemParametersInfo(SetDeskWallpaper, 0, dest, UpdateIniAndBroadcast))
            return "O Windows não aceitou a imagem como papel de parede.";
        try
        {
            await SaveOriginalLockImageAsync(folder);
            await SetLockImageAsync(dest);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Imagem da tela de bloqueio", ex);
            return "Papel de parede trocado; a tela de bloqueio não aceitou a imagem.";
        }
        Log.Info($"Papel de parede: {Path.GetFileName(source)} (área de trabalho e tela de bloqueio)");
        return null;
    }

    /// <summary>A imagem de antes: "" = não havia nenhuma; null = não está no backup (já voltou) ou está ilegível, e nada deve mudar.</summary>
    public static string? ImageBefore(IReadOnlyDictionary<string, WindowsTweaks.Saved> backup) =>
        !backup.TryGetValue(WindowsTweaks.WallpaperValues[0].BackupKey, out var saved) ? null
        : saved.Existed ? saved.Data as string : "";

    /// <summary>Volta o papel de parede e a imagem da tela de bloqueio de antes do MacShell. null = os dois voltaram.</summary>
    public static async Task<string?> RestoreAsync()
    {
        string? problem = await Task.Run(RestoreDesktop);     // a imagem pode estar numa pasta de rede fora do ar
        bool? lockBack = null;
        if (OriginalLockImage(MacShellHost.DataFolder) is { } lockImage)
        {
            try
            {
                await SetLockImageAsync(lockImage);
                lockBack = true;
                File.Delete(lockImage);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Log.Error("Imagem da tela de bloqueio", ex);
                lockBack ??= false;            // já voltou, e só a cópia não pôde ser apagada
            }
        }
        string? message = DescribeRestore(problem, lockBack);
        Log.Info("Papel de parede, voltar: " + (message ?? "área de trabalho e tela de bloqueio de volta"));
        return message;
    }

    /// <summary>Devolve o que deu errado; null = voltou.</summary>
    private static string? RestoreDesktop()
    {
        const string Kept = "O papel de parede não mudou: ", Choose = " Escolha uma em Configurações > Personalização.";
        var backup = WindowsTweaks.LoadBackup();
        if (WindowsTweaks.BackupLost) return Kept + "o arquivo com o de antes (backup.json) está estragado e sem cópia." + Choose;
        var lost = WindowsTweaks.Unreadable(WindowsTweaks.WallpaperValues, backup);
        // Sem a imagem de antes, o encaixe dela também fica como está
        if (lost.Contains(WindowsTweaks.WallpaperValues[0].Name)) return Kept + "o de antes está ilegível no backup.json." + Choose;
        if (ImageBefore(backup) is not { } before) return Kept + "a imagem de antes já tinha voltado.";
        if (before != "" && !File.Exists(Environment.ExpandEnvironmentVariables(before)))
            return Kept + $"a imagem de antes não foi encontrada em {before}." + Choose;
        WindowsTweaks.Restore(WindowsTweaks.WallpaperValues);
        if (!SystemParametersInfo(SetDeskWallpaper, 0, before, UpdateIniAndBroadcast))
        {
            Log.Error($"Papel de parede: o Windows recusou a imagem de antes ({before})", new System.ComponentModel.Win32Exception());
            return $"O Windows não aceitou a imagem de antes ({before})." + Choose;
        }
        return lost.Count == 0 ? null
            : "O papel de parede de antes voltou, mas o encaixe dele está ilegível no backup.json: confira em Configurações > Personalização.";
    }

    /// <summary>desktopProblem null = a imagem voltou. lockBack: true = voltou, false = falhou, null = não havia cópia.</summary>
    public static string? DescribeRestore(string? desktopProblem, bool? lockBack) =>
        desktopProblem is null && lockBack == true ? null
        : (desktopProblem ?? "Papel de parede de antes de volta.") + lockBack switch
        {
            true => " A tela de bloqueio de antes voltou.",
            false => " A tela de bloqueio não voltou: escolha a imagem em Configurações > Personalização.",
            null => " A tela de bloqueio não mudou: não há cópia da imagem de antes.",
        };

    /// <summary>As cópias de trocas passadas, menos a imagem de agora e a que "voltar ao anterior" ainda vai usar.</summary>
    public static IEnumerable<string> OldCopies(IEnumerable<string> files, string current, string? before) =>
        files.Where(f => !f.Equals(current, StringComparison.OrdinalIgnoreCase) && !f.Equals(before, StringComparison.OrdinalIgnoreCase));

    private static string? OriginalLockImage(string folder) =>
        new[] { "jpg", "png" }.Select(e => Path.Combine(folder, "tela-bloqueio-original." + e)).FirstOrDefault(File.Exists);

    /// <summary>Guarda a imagem atual da tela de bloqueio uma vez, antes da primeira troca.</summary>
    private static async Task SaveOriginalLockImageAsync(string folder)
    {
        if (OriginalLockImage(folder) is not null) return;
        using var stream = global::Windows.System.UserProfile.LockScreen.GetImageStream()?.AsStreamForRead();
        if (stream is null) return;
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory);
        byte[] bytes = memory.ToArray();
        if (bytes.Length < 8) return;
        string ext = bytes[0] == 0x89 && bytes[1] == 0x50 ? "png" : "jpg";
        await File.WriteAllBytesAsync(Path.Combine(folder, "tela-bloqueio-original." + ext), bytes);
    }

    private static async Task SetLockImageAsync(string path)
    {
        var file = await global::Windows.Storage.StorageFile.GetFileFromPathAsync(path);
        await global::Windows.System.UserProfile.LockScreen.SetImageFileAsync(file);
    }
}
