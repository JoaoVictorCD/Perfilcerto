using System;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>
/// As fontes que vão dentro do .exe: nenhuma variável (o WPF falha com elas) e cada família com a
/// licença OFL junto.
/// </summary>
public class EmbeddedFontTests
{
    private static string FontsDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "PerfilCerto", "Fontes")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "PerfilCerto", "Fontes");
    }

    private static string[] Tables(string file)
    {
        byte[] b = File.ReadAllBytes(file);
        int count = (b[4] << 8) | b[5];
        return Enumerable.Range(0, count).Select(i => Encoding.ASCII.GetString(b, 12 + i * 16, 4)).ToArray();
    }

    [Fact]
    public void FontsAreStaticAndLicensed()
    {
        string dir = FontsDir();
        var fonts = Directory.GetFiles(dir, "*.ttf");
        Assert.Equal(15, fonts.Length);                                      // 5 famílias × 3 pesos
        foreach (string f in fonts)
        {
            var tables = Tables(f);
            Assert.Contains("cmap", tables);
            Assert.DoesNotContain("fvar", tables);                             // fonte variável: proibida
            string family = Path.GetFileNameWithoutExtension(f).Split('-')[0];
            Assert.True(File.Exists(Path.Combine(dir, $"OFL-{family}.txt")), $"{family} sem licença");
        }
    }
}
