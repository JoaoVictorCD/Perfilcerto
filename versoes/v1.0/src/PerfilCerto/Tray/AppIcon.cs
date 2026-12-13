using System.IO;
using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PerfilCerto.App.Tray;

/// <summary>O ícone (fundo escuro, borda cáqui e três barras crescentes), embutido no .exe.</summary>
public static class AppIcon
{
    private static Stream Open() =>
        Assembly.GetExecutingAssembly().GetManifestResourceStream("perfilcerto.ico")
        ?? throw new FileNotFoundException("perfilcerto.ico não foi embutido no programa");

    public static System.Drawing.Icon ForTray()
    {
        using var s = Open();
        return new System.Drawing.Icon(s, System.Windows.Forms.SystemInformation.SmallIconSize);
    }

    public static ImageSource ForWindow()
    {
        using var s = Open();
        var decoder = new IconBitmapDecoder(s, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        return decoder.Frames[decoder.Frames.Count - 1];
    }
}
