using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using MacShell;
using Windows.Management.Deployment;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>O dock do MacShell: atalhos de apps da Loja e o espaço dele na tela.</summary>
public class DockTests
{
    private const string Old = @"C:\Program Files\WindowsApps\Claude_19.39161.4.0_x64__pzs8sxrjxfjjc\app\claude.exe";
    private const string New = @"C:\Program Files\WindowsApps\Claude_19.56994.1.0_x64__pzs8sxrjxfjjc\app\claude.exe";

    [Fact]
    public void StoreAppIsTheSameAfterAnUpdate()
    {
        Assert.True(AppDaLoja.Mesmo(Old, New));
        Assert.True(Janelas.Corresponde(Old, New));                                              // o ponto de "aberto" no dock
        Assert.False(AppDaLoja.Mesmo(Old, New.Replace("claude.exe", "outro.exe")));
        Assert.False(AppDaLoja.Mesmo(Old, New.Replace("pzs8sxrjxfjjc", "outroeditor00")));
        Assert.False(AppDaLoja.Mesmo(@"C:\a.exe", @"C:\a.exe"));                                 // não é da Loja
        Assert.False(AppDaLoja.Mesmo(@"C:\Program Files\WindowsApps\solto.exe", Old));
        Assert.False(AppDaLoja.Mesmo(null, Old));
    }

    /// <summary>Janela de programa com administrador: o Windows nega o comando direto, e o dock faz o pedido do menu.</summary>
    [Theory]
    [InlineData(0, 0, false, 0)]             // janela comum: só o comando direto
    [InlineData(5, 0, true, 0)]              // negado, e o pedido passou
    [InlineData(5, 5, true, 5)]              // negado dos dois jeitos: o erro vai para o registro
    [InlineData(1400, 0, false, 0)]          // a janela já fechou: nada a pedir
    public void DockAsksWhenWindowsDeniesTheCommand(int direct, int request, bool asked, int left)
    {
        bool requested = false;
        int error = Janelas.Mudar(() => direct, () => { requested = true; return request; });
        Assert.Equal((asked, left), (requested, error));
    }

    [Theory]
    [InlineData(1, 0, false, true)]          // a única janela, aberta na frente: minimiza
    [InlineData(1, 0, true, false)]          // na frente, mas ainda minimizada (programa lento): abre
    [InlineData(1, -1, false, false)]        // atrás de outra: vem para a frente
    [InlineData(2, 0, false, false)]         // várias: passa para a próxima
    public void DockOnlyMinimizesAWindowThatIsOpen(int windows, int front, bool minimized, bool expected) =>
        Assert.Equal(expected, Janelas.DeveMinimizar(windows, front, minimized));

    [Fact]
    public void ShortcutFindsTheInstalledVersion()
    {
        // Um app da Loja qualquer deste Windows, com o número da versão trocado por um que não existe
        var app = new PackageManager().FindPackagesForUser("")
            .Select(p => { try { return Directory.GetFiles(p.InstalledLocation.Path, "*.exe").FirstOrDefault(); } catch (Exception) { return null; } })
            .FirstOrDefault(f => f is not null && AppDaLoja.Separar(f, out _, out _));
        if (app is null) return;                                                                 // Windows sem apps da Loja (GitHub)
        string folder = app.Split('\\').First(x => x.Count(c => c == '_') == 4);
        string[] parts = folder.Split('_');
        parts[1] = "0.0.0.1";
        string stale = app.Replace(folder, string.Join("_", parts));
        string found = AppDaLoja.Atual(stale);                                                   // pode haver mais de uma versão instalada
        Assert.True(File.Exists(found), found);
        Assert.True(AppDaLoja.Mesmo(app, found), found);
    }

    [Fact]
    public void UnknownOrCommonPathStaysAsItIs()
    {
        const string gone = @"C:\Program Files\WindowsApps\NaoExiste_1.0.0.0_x64__abcdefghijklm\a.exe";
        Assert.Equal(gone, AppDaLoja.Atual(gone));
        Assert.Equal(@"C:\nada\b.exe", AppDaLoja.Atual(@"C:\nada\b.exe"));
        Assert.Equal("shell:RecycleBinFolder", AppDaLoja.Atual("shell:RecycleBinFolder"));
    }

    [Fact]
    public void DockThatHidesNeverTouchesTheWorkArea()
    {
        Exception? error = null;
        var thread = new Thread(() => { try { PlaceAndRemove(); } catch (Exception ex) { error = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }

    private static void PlaceAndRemove()
    {
        var window = new Window { Left = -5000, Width = 50, Height = 50, ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None };
        window.Show();
        // Lido direto do Windows: o SystemParameters.WorkArea do WPF guarda o valor antigo
        var before = Tela.Listar()[0];
        var bar = new AppBar(window, AppBar.BASE, 78, 0, "Teste", before.Area, reserva: false);
        try
        {
            bar.Registrar();
            Assert.Equal(before.Trabalho, Tela.Listar()[0].Trabalho);
            bar.DefinirEspessura(40);
            Assert.Equal(before.Trabalho, Tela.Listar()[0].Trabalho);
        }
        finally { bar.Remover(); window.Close(); }
        Assert.Equal(before.Trabalho, Tela.Listar()[0].Trabalho);
    }

    [Theory]
    [InlineData(1440, true)]        // encaixada até embaixo
    [InlineData(1400, true)]
    [InlineData(1362, false)]       // termina onde o dock começa
    [InlineData(720, false)]        // só na metade de cima
    public void SnappedWindowHidesTheDockOnlyWhenItReachesIt(int windowBottom, bool hides) =>
        Assert.Equal(hides, DockJanela.AlcancaODock(windowBottom, 1440, 78));
}
