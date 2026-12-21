using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PerfilCerto.Core;
using PerfilCerto.Hardware;

namespace PerfilCerto.App.UI;

/// <summary>
/// Aba Ajustes, galeria de papéis de parede: lê uma pasta e mostra uma miniatura de cada imagem e vídeo.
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
                try { thumb = IsVideo(file) ? ShellThumb.Get(file, ThumbW * 2, ThumbH * 2) : ImageThumb(file); }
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
        string? video = MacShellSettings.Video();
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
        cfg.Save();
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
                message = $"Não foi possível: {ex.Message}";
            }
            _macShellBusy = false;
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
        cfg.Save();
        if (MacShellSettings.Video() is not null)
        {
            _macShellBusy = false;
            await ChangeVideoWallpaper(null);
            message += " O papel de parede animado foi desligado para a imagem aparecer.";
        }
        return message;
    }
}

/// <summary>A miniatura que o Windows mostra no Explorador (serve para vídeos).</summary>
internal static class ShellThumb
{
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(Size size, int flags, out IntPtr bitmap);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Size { public int Cx, Cy; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, IntPtr bindContext,
        [MarshalAs(UnmanagedType.LPStruct)] Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);

    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);

    public static BitmapSource? Get(string path, int width, int height)
    {
        SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out var factory);
        try
        {
            if (factory.GetImage(new Size { Cx = width, Cy = height }, 0, out IntPtr hbm) != 0 || hbm == IntPtr.Zero) return null;
            try
            {
                var source = Imaging.CreateBitmapSourceFromHBitmap(hbm, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            finally { DeleteObject(hbm); }
        }
        finally { Marshal.ReleaseComObject(factory); }
    }
}
