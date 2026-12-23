using System;
using System.Runtime.InteropServices;
using System.Threading;
using MacShell;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>O papel de parede animado: a emenda do loop e os avisos de tela bloqueada ou apagada.</summary>
public class AnimatedWallpaperTests
{
    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    [Fact]
    public void LoopsJustBeforeTheEnd()
    {
        var length = TimeSpan.FromSeconds(30);
        Assert.Equal(length - PapelAnimado.AntesDoFim, PapelAnimado.EsperaAteEmenda(length, TimeSpan.Zero));
        Assert.Equal(TimeSpan.FromSeconds(10) - PapelAnimado.AntesDoFim, PapelAnimado.EsperaAteEmenda(length, TimeSpan.FromSeconds(20)));
        Assert.Equal(TimeSpan.Zero, PapelAnimado.EsperaAteEmenda(length, length - PapelAnimado.AntesDoFim));
        Assert.Equal(TimeSpan.Zero, PapelAnimado.EsperaAteEmenda(length, length));
        // A 1 ms da emenda: não dispara de 1 em 1 ms se o vídeo travar ali
        Assert.Equal(PapelAnimado.EsperaMinima,
                     PapelAnimado.EsperaAteEmenda(length, length - PapelAnimado.AntesDoFim - TimeSpan.FromMilliseconds(1)));
        Assert.Null(PapelAnimado.EsperaAteEmenda(TimeSpan.FromMilliseconds(500), TimeSpan.Zero));   // curto demais
        Assert.Null(PapelAnimado.EsperaAteEmenda(TimeSpan.Zero, TimeSpan.Zero));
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
