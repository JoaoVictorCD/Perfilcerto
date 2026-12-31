using System;
using System.Threading.Tasks;
using System.Windows;
using PerfilCerto.Core;
using PerfilCerto.Hardware;

namespace PerfilCerto.App.UI;

/// <summary>Aba Personalização: papel de parede, parado e em vídeo.</summary>
public partial class MainWindow
{
    // -- papel de parede -----------------------------------------------------------------
    private void ShowWallpaper(string? message = null)
    {
        string? current = Wallpaper.Current;
        WallpaperState.Text = string.IsNullOrEmpty(current)
            ? "Sem papel de parede (cor sólida)."
            : $"Agora: {System.IO.Path.GetFileName(current)}. A imagem escolhida vale na área de trabalho (preenchendo a tela) e na tela de bloqueio, e fica guardada na pasta do MacShell.";
        bool canRestore = false;
        try { canRestore = Wallpaper.CanRestore; }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            Log.Error("Papel de parede: backup.json sem leitura", ex);
            message ??= $"Não deu para ver se há um papel de parede anterior: {Files.Reason(ex)}. Reabra a aba para tentar de novo.";
        }
        if (message is null && WindowsTweaks.BackupLost)
            message = "O arquivo com o papel de parede de antes (backup.json) está estragado e sem cópia: \"Voltar ao anterior\" não está disponível.";
        BtnWallpaperBack.Visibility = canRestore ? Visibility.Visible : Visibility.Collapsed;
        BtnWallpaper.IsEnabled = BtnWallpaperBack.IsEnabled = !_macShellBusy;
        if (message is not null) WallpaperStatus.Text = message;
    }

    private async void Wallpaper_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Escolher papel de parede",
            Filter = "Imagens|*.jpg;*.jpeg;*.png;*.bmp",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };
        if (dialog.ShowDialog(this) != true) return;
        _macShellBusy = true;
        string message;
        try
        {
            ShowWallpaper("Aplicando...");
            message = await ApplyImageWallpaper(dialog.FileName);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Papel de parede", ex);
            message = $"Não foi possível: {Files.Reason(ex)}.";
        }
        _macShellBusy = false;
        ShowMacShell(MacShellStatus.Text);                 // religa também os botões da Barra do Mac
        ShowWallpaper(message);
    }

    private async void WallpaperBack_Click(object sender, RoutedEventArgs e)
    {
        _macShellBusy = true;
        string message;
        try
        {
            ShowWallpaper("Voltando...");
            message = await Wallpaper.RestoreAsync() ?? "Papel de parede e tela de bloqueio de antes de volta.";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Papel de parede", ex);
            message = $"Não foi possível: {Files.Reason(ex)}.";
        }
        _macShellBusy = false;
        ShowMacShell(MacShellStatus.Text);                 // religa também os botões da Barra do Mac
        ShowWallpaper(message);
    }

    // -- papel de parede animado (vídeo atrás dos ícones, desenhado pelo MacShell) ------------
    private void ShowVideoWallpaper(string? message = null)
    {
        _macShellReading = MacShellReading.Load(_macShellReading);
        string? video = _macShellReading.Video;
        VideoWallState.Text = _macShellReading.Problem ?? (video is null
            ? "Desligado."
            : MacShellSettings.DescribeVideo(video, System.IO.File.Exists(video), MacShellHost.IsRunning));
        BtnVideoWallOff.Visibility = video is null ? Visibility.Collapsed : Visibility.Visible;
        BtnVideoWall.IsEnabled = BtnVideoWallOff.IsEnabled = !_macShellBusy;
        if (message is not null) VideoWallStatus.Text = message;
    }

    private async void VideoWall_Click(object sender, RoutedEventArgs e) => await ChooseVideoWallpaper();

    private async Task ChooseVideoWallpaper()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Escolher vídeo para o papel de parede",
            Filter = "Vídeos|*.mp4;*.m4v;*.mov;*.wmv",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        };
        if (dialog.ShowDialog(this) != true) return;
        await ChangeVideoWallpaper(dialog.FileName);
    }

    private async void VideoWallOff_Click(object sender, RoutedEventArgs e) => await ChangeVideoWallpaper(null);

    private async Task ChangeVideoWallpaper(string? source)
    {
        string? exe = Environment.ProcessPath;
        _macShellBusy = true;
        string message;
        try
        {
            ShowVideoStep(source is null ? "Desligando..." : "Copiando o vídeo e abrindo...");
            message = await Task.Run(() =>
            {
                if (exe is null) return "Não foi possível: o Windows não disse onde está o PerfilCerto.";
                string? problem = source is null ? MacShellFeatures.Uninstall(exe, MacShellFeatures.Video)
                                                 : MacShellFeatures.Install(exe, MacShellFeatures.Video, source);
                if (problem is not null) return problem;
                Log.Info(source is null ? "Aparência: papel de parede animado desligado" : $"Aparência: papel de parede animado {System.IO.Path.GetFileName(source)}");
                return source is null ? "Desligado." : "Pronto: o vídeo aparece em instantes atrás dos ícones (com um jogo aberto, só depois dele).";
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Papel de parede animado", ex);
            message = $"Não foi possível: {Files.Reason(ex)}.";
        }
        await Task.Delay(1500);
        _macShellBusy = false;
        ShowVideoStep(message);
    }

    /// <summary>O papel animado é escolhido em duas partes da aba (Recursos e Papel de parede): o andamento e o erro aparecem nas duas.</summary>
    private void ShowVideoStep(string message)
    {
        ShowFeatureStep($"Papel de parede animado: {message}");
        ShowVideoWallpaper(message);
    }
}
