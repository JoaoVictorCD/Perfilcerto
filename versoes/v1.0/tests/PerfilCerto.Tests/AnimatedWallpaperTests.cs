using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using MacShell;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>O papel de parede animado: a emenda do loop e os avisos de tela bloqueada ou apagada.</summary>
public class AnimatedWallpaperTests
{
    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(int exStyle, string className, string? name, int style, int x, int y, int width, int height,
                                                IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    /// <summary>O Windows cria outra camada do papel de parede por cima do vídeo ao trocar a imagem.</summary>
    [Fact]
    public void FindsOnlyTheWindowsWallpaperLayersAboveTheVideo() => OnStaThread(() =>
    {
        using var desktop = new HwndSource(new HwndSourceParameters("teste") { WindowStyle = 0, Width = 10, Height = 10 });
        IntPtr Child(string className) =>                                          // cada uma nasce abaixo das anteriores
            CreateWindowEx(0, className, null, 0x40000000, 0, 0, 1, 1, desktop.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        IntPtr first = Child("Static"), icons = Child("Button"), video = Child("Edit"), last = Child("Static");
        Assert.All(new[] { first, icons, video, last }, h => Assert.NotEqual(IntPtr.Zero, h));

        var above = PapelAnimado.FundosPorCima(new[] { video }, "Static");
        Assert.Single(above);
        Assert.Contains(first, above);
        Assert.Empty(PapelAnimado.FundosPorCima(new[] { first }, "Static"));
    });

    /// <summary>Um tocador só para todas as telas: ele só para quando nenhuma mostra a área de trabalho.</summary>
    [Fact]
    public void TheVideoStopsOnlyWhenNoScreenShowsIt()
    {
        IntPtr a = 1, b = 2;
        Assert.Null(PapelAnimado.MotivoDasTelas(new[] { a, b }, IntPtr.Zero, new[] { a }));
        Assert.Null(PapelAnimado.MotivoDasTelas(new[] { a, b }, b, Array.Empty<IntPtr>()));
        Assert.NotNull(PapelAnimado.MotivoDasTelas(new[] { a, b }, b, new[] { a }));
        Assert.NotNull(PapelAnimado.MotivoDasTelas(new[] { a }, IntPtr.Zero, new[] { a }));
    }

    [Theory]
    [InlineData(2560, 1440, 2560, 1440)]       // o mesmo do vídeo
    [InlineData(3840, 2160, 2560, 1440)]       // vídeo 4K: desenhado no tamanho da maior tela
    [InlineData(1280, 720, 1280, 720)]         // menor que a tela: não aumenta (o compositor estica)
    [InlineData(2160, 3840, 2160, 3840)]       // em pé: a largura de 2560 pede o vídeo inteiro
    public void TheVideoIsDrawnNoLargerThanNeeded(double w, double h, double expectedW, double expectedH)
    {
        var screens = new[] { new Windows.Foundation.Size(1920, 1200), new Windows.Foundation.Size(2560, 1440) };
        Assert.Equal(new Windows.Foundation.Size(expectedW, expectedH), TocadorDoPapel.TamanhoDoDesenho(new Windows.Foundation.Size(w, h), screens));
        Assert.Null(TocadorDoPapel.TamanhoDoDesenho(new Windows.Foundation.Size(0, 0), screens));
    }

    /// <summary>Com a barra sólida, a tela do vídeo começa onde a barra termina.</summary>
    [Theory]
    [InlineData(0, 1440, 32, true, 32)]
    [InlineData(240, 1440, 272, true, 272)]        // segundo monitor, mais baixo que o principal
    [InlineData(0, 1440, 32, false, 0)]            // barra transparente: o vídeo continua atrás dela
    [InlineData(0, 1440, 0, true, 0)]              // ninguém reservou o topo
    [InlineData(0, 1200, 900, true, 0)]            // reserva sem sentido
    [InlineData(240, 1440, 200, true, 240)]
    public void TheVideoStartsBelowASolidBar(int top, int bottom, int workTop, bool solid, int expectedTop)
    {
        var screen = new Native.RECT { left = 2560, top = top, right = 4480, bottom = bottom };
        var work = new Native.RECT { left = 2560, top = workTop, right = 4480, bottom = bottom - 48 };
        var video = PapelAnimado.AreaDoVideo(screen, work, solid);
        Assert.Equal((2560, expectedTop, 4480, bottom), (video.left, video.top, video.right, video.bottom));      // só o topo muda
    }

    [Fact]
    public void OnlyAMaximizedWindowInSightCoversTheMonitor() => OnStaThread(() =>
    {
        var window = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Opacity = 0,          // não pisca na tela
            ShowActivated = false, ShowInTaskbar = false, Width = 200, Height = 200,
        };
        window.Show();
        IntPtr handle = new WindowInteropHelper(window).Handle;
        const int ExStyle = -20, NoActivate = 0x08000000, ClickThrough = 0x20;
        int style = GetWindowLong(handle, ExStyle) | NoActivate;       // maximizar não tira o foco de quem usa o PC
        SetWindowLong(handle, ExStyle, style);
        try
        {
            Assert.False(Janelas.CobreOMonitor(handle));
            window.WindowState = WindowState.Maximized;
            Assert.True(Janelas.CobreOMonitor(handle));
            Assert.Contains(MonitorFromWindow(handle, 2), Janelas.MonitoresCobertos());
            SetWindowLong(handle, ExStyle, style | ClickThrough);      // sobreposição: a área de trabalho aparece atrás
            Assert.False(Janelas.CobreOMonitor(handle));
            SetWindowLong(handle, ExStyle, style);
            window.WindowState = WindowState.Minimized;
            Assert.False(Janelas.CobreOMonitor(handle));
            window.WindowState = WindowState.Maximized;
            window.Hide();
            Assert.False(Janelas.CobreOMonitor(handle));
        }
        finally { window.Close(); }
        Assert.False(Janelas.CobreOMonitor(handle));                   // janela que já fechou
    });

    [Fact]
    public void WidgetsStopBehindAMaximizedWindowOfTheirScreen() => OnStaThread(() =>
    {
        Window Invisible() => new()
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Opacity = 0,
            ShowActivated = false, ShowInTaskbar = false, Left = 0, Top = 0, Width = 200, Height = 200,
        };
        Window widgets = Invisible(), program = Invisible();
        widgets.Show();
        program.Show();
        IntPtr behind = new WindowInteropHelper(widgets).Handle, front = new WindowInteropHelper(program).Handle;
        const int ExStyle = -20, NoActivate = 0x08000000;
        SetWindowLong(front, ExStyle, GetWindowLong(front, ExStyle) | NoActivate);
        try
        {
            program.WindowState = WindowState.Maximized;
            Assert.Equal(MonitorFromWindow(behind, 2), MonitorFromWindow(front, 2));
            Assert.True(Janelas.AtrasDeMaximizada(behind));
        }
        finally { program.Close(); widgets.Close(); }
    });

    [Fact]
    public void WidgetsKeepRunningWhenOnlyTheOtherScreenIsCovered()
    {
        IntPtr left = 1, right = 2;
        Assert.False(Janelas.AtrasDeMaximizada(left, new HashSet<IntPtr> { right }));
        Assert.False(Janelas.AtrasDeMaximizada(left, new HashSet<IntPtr>()));
        Assert.True(Janelas.AtrasDeMaximizada(left, new HashSet<IntPtr> { left, right }));
    }

    [Fact]
    public void ScreenLockAndDisplayOffAreReportedOnceEach() => OnStaThread(() =>
    {
        using var watch = new VigiaDaTela();
        int changes = 0;
        watch.Mudou += () => changes++;

        Session(watch, VigiaDaTela.WTS_SESSION_LOCK);
        Session(watch, VigiaDaTela.WTS_SESSION_LOCK);                  // repetido: não avisa de novo
        Assert.True(watch.Bloqueada);
        Assert.Equal(1, changes);

        Display(watch, VigiaDaTela.EstadoDoMonitor, 0);                // apagou com a tela bloqueada
        Session(watch, VigiaDaTela.WTS_SESSION_UNLOCK);
        Assert.False(watch.Bloqueada);
        Assert.True(watch.Apagada);

        Display(watch, Guid.NewGuid(), 1);                             // outro ajuste de energia: ignorado
        Assert.True(watch.Apagada);
        Display(watch, VigiaDaTela.EstadoDoMonitor, 2);                // escurecida ainda aparece
        Assert.False(watch.Apagada);
        Session(watch, 5);                                             // logon: não muda nada
        Assert.Equal(4, changes);
    });

    private static void Session(VigiaDaTela watch, int reason) =>
        SendMessage(watch.Handle, VigiaDaTela.WM_WTSSESSION_CHANGE, reason, IntPtr.Zero);

    private static void Display(VigiaDaTela watch, Guid setting, int state)
    {
        IntPtr data = Marshal.AllocHGlobal(24);                        // POWERBROADCAST_SETTING com um DWORD
        try
        {
            Marshal.StructureToPtr(setting, data, false);
            Marshal.WriteInt32(data, 16, 4);
            Marshal.WriteInt32(data, 20, state);
            SendMessage(watch.Handle, VigiaDaTela.WM_POWERBROADCAST, VigiaDaTela.PBT_POWERSETTINGCHANGE, data);
        }
        finally { Marshal.FreeHGlobal(data); }
    }

    private static void OnStaThread(Action test)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { test(); } catch (Exception ex) { error = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }
}
