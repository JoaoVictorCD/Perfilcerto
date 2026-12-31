using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PerfilCerto.Core;
using PerfilCerto.Hardware;

namespace PerfilCerto.App.UI;

/// <summary>
/// Aba Personalização, galeria de papéis de parede: lê uma pasta e mostra uma miniatura de cada imagem e vídeo.
/// Um clique aplica: imagem na área de trabalho e na tela de bloqueio; vídeo como papel de parede animado.
/// </summary>
public partial class MainWindow
{
    private const int GalleryMax = 80;
    private const int ThumbW = 192, ThumbH = 108;
    private int _galleryLoad;

    private static bool IsImage(string f) => Wallpaper.Extensions.Contains(Path.GetExtension(f).ToLowerInvariant());
    private static bool IsVideo(string f) => MacShellSettings.VideoExtensions.Contains(Path.GetExtension(f).ToLowerInvariant());

    /// <summary>A escolhida; senão a pasta onde ficam os papéis feitos para o PerfilCerto; senão Imagens.</summary>
    private static string? GalleryFolderPath()
    {
        string? chosen = Config.Load().WallpaperFolder;
        if (!string.IsNullOrEmpty(chosen)) return chosen;
        string ours = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents", "MacShell", "Papeis de parede");
        if (Directory.Exists(ours)) return ours;
        string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        return Directory.Exists(pictures) ? pictures : null;
    }

    private void LoadGallery(string? message = null)
    {
        int load = Interlocked.Increment(ref _galleryLoad);
        GalleryItems.Children.Clear();
        string? folder = GalleryFolderPath();
        GalleryFolder.Text = folder is null ? "Nenhuma pasta escolhida." : $"Pasta: {folder}";
        GalleryFolder.ToolTip = folder;
        if (folder is null || !Directory.Exists(folder))
        {
            GalleryStatus.Text = message ?? "Escolha uma pasta com imagens (JPG, PNG, BMP) ou vídeos (MP4, M4V, MOV, WMV).";
            return;
        }
        List<string> files;
        try
        {
            files = Directory.EnumerateFiles(folder).Where(f => IsImage(f) || IsVideo(f))
                .OrderBy(f => Path.GetFileName(f), StringComparer.CurrentCultureIgnoreCase).Take(GalleryMax + 1).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            GalleryStatus.Text = $"Não deu para ler a pasta: {ex.Message}";
            return;
        }
        var pending = new List<(string File, Image Target)>();
        foreach (string f in files.Take(GalleryMax))
        {
            var image = new Image { Width = ThumbW, Height = ThumbH, Stretch = Stretch.UniformToFill };
            var picture = new Grid { Width = ThumbW, Height = ThumbH, ClipToBounds = true };
            picture.Children.Add(image);
            if (IsVideo(f))
            {
                var badge = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(0xCC, 0, 0, 0)), Padding = new Thickness(6, 2, 6, 2),
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(6),
                    Child = new TextBlock { Text = "▶ VÍDEO", Foreground = Brushes.White, FontSize = 10, FontWeight = FontWeights.SemiBold },
                };
                picture.Children.Add(badge);
            }
            var name = new TextBlock
            {
                Text = Path.GetFileNameWithoutExtension(f), Width = ThumbW - 12, Margin = new Thickness(6, 5, 6, 6),
                TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12,
            };
            name.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            var content = new StackPanel();
            content.Children.Add(picture);
            content.Children.Add(name);
            var button = new Button { Content = content, DataContext = f, Style = (Style)FindResource("ThumbButton"), ToolTip = Path.GetFileName(f) };
            AutomationProperties_SetName(button, (IsVideo(f) ? "Vídeo " : "Imagem ") + Path.GetFileNameWithoutExtension(f));
            button.Click += GalleryItem_Click;
            GalleryItems.Children.Add(button);
            pending.Add((f, image));
        }
        int images = files.Take(GalleryMax).Count(IsImage), videos = files.Take(GalleryMax).Count(IsVideo);
        GalleryStatus.Text = message ?? (files.Count == 0
            ? "Nenhuma imagem ou vídeo nesta pasta."
            : $"{images} imagem(ns) e {videos} vídeo(s)" + (files.Count > GalleryMax ? $" (mostrando os primeiros {GalleryMax})" : "") +
              ". Clique em uma para aplicar; a atual fica com a borda destacada.");
        MarkCurrentWallpaper();

        // Miniaturas fora da janela: imagens pelo decodificador do WPF, vídeos pela miniatura do Windows
        var worker = new Thread(() =>
        {
            foreach (var (file, target) in pending)
            {
                if (Volatile.Read(ref _galleryLoad) != load) return;
                BitmapSource? thumb = null;
                try { thumb = IsVideo(file) ? global::MacShell.Icones.Miniatura(file, ThumbW * 2, ThumbH * 2) : ImageThumb(file); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { Log.Info($"Galeria: sem miniatura para {Path.GetFileName(file)} ({ex.Message})"); }
                if (thumb is not null) Dispatcher.InvokeAsync(() => target.Source = thumb);
            }
        }) { IsBackground = true, Name = "galeria-miniaturas" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
    }

    private static void AutomationProperties_SetName(DependencyObject o, string name) =>
        System.Windows.Automation.AutomationProperties.SetName(o, name);

    private static BitmapSource ImageThumb(string file)
    {
        var b = new BitmapImage();
        b.BeginInit();
        b.UriSource = new Uri(file);
        b.DecodePixelWidth = ThumbW * 2;
        b.CacheOption = BitmapCacheOption.OnLoad;          // não deixa o arquivo preso
        b.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        b.EndInit();
        b.Freeze();
        return b;
    }

    /// <summary>A borda de destaque na imagem ou no vídeo em uso.</summary>
    private void MarkCurrentWallpaper()
    {
        string? video = MacShellReading.Load(_macShellReading).Video;
        string? image = Config.Load().WallpaperSource;
        foreach (var b in GalleryItems.Children.OfType<Button>())
        {
            string f = (string)b.DataContext;
            bool current = video is not null
                ? IsVideo(f) && Path.GetFileName(f).Equals(Path.GetFileName(video), StringComparison.OrdinalIgnoreCase)
                : IsImage(f) && f.Equals(image, StringComparison.OrdinalIgnoreCase);
            b.Tag = current ? "atual" : null;
        }
    }

    private void GalleryFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Pasta com papéis de parede", InitialDirectory = GalleryFolderPath() ?? "" };
        if (dialog.ShowDialog(this) != true) return;
        var cfg = Config.Load();
        cfg.WallpaperFolder = dialog.FolderName;
        if (cfg.TrySave() is string problem)
        {
            GalleryStatus.Text = problem;
            return;
        }
        LoadGallery();
    }

    private void GalleryRefresh_Click(object sender, RoutedEventArgs e) => LoadGallery();

    private async void GalleryItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: string file } || _macShellBusy) return;
        if (IsVideo(file))
        {
            GalleryStatus.Text = $"Colocando {Path.GetFileNameWithoutExtension(file)} como papel de parede animado...";
            await ChangeVideoWallpaper(file);
            GalleryStatus.Text = VideoWallStatus.Text;
        }
        else
        {
            _macShellBusy = true;
            GalleryStatus.Text = $"Aplicando {Path.GetFileNameWithoutExtension(file)}...";
            string message;
            try { message = await ApplyImageWallpaper(file); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Log.Error("Papel de parede", ex);
                message = $"Não foi possível: {Files.Reason(ex)}.";
            }
            _macShellBusy = false;
            ShowMacShell(MacShellStatus.Text);             // religa também os botões da Barra do Mac
            GalleryStatus.Text = message;
            ShowWallpaper(message);
        }
        MarkCurrentWallpaper();
    }

    /// <summary>Aplica a imagem e lembra de onde veio; com o vídeo animado ligado, desliga-o para a imagem aparecer.</summary>
    private async Task<string> ApplyImageWallpaper(string file)
    {
        string message = await Wallpaper.ApplyAsync(file) ?? "Pronto.";
        var cfg = Config.Load();
        cfg.WallpaperSource = file;
        if (cfg.TrySave() is string problem) message += " A galeria não vai marcar esta imagem. " + problem;
        var reading = MacShellReading.Load(_macShellReading);
        if (reading.Problem is not null)
            message += " Mas não deu para ver se o papel de parede animado está ligado: se ele cobrir a imagem, desligue-o em Papel de parede.";
        else if (reading.Video is not null)
        {
            _macShellBusy = false;
            await ChangeVideoWallpaper(null);
            message += " O papel de parede animado foi desligado para a imagem aparecer.";
        }
        return message;
    }
}
