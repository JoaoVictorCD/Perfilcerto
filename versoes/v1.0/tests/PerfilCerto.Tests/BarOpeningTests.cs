using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MacShell;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>A abertura da barra: ícones da dock sem prender a tela e o tempo de cada etapa no registro.</summary>
[Collection("Ícones")]        // o cache de ícones é de uma thread de tela só
public class BarOpeningTests
{
    private static void OnScreenThread(Action test)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { test(); } catch (Exception ex) { error = ex; } }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "O teste não terminou.");
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }

    /// <summary>Deixa a thread da tela atender o que está na fila.</summary>
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    [Fact]
    public void TwoDocksAskingForTheSameIconsShareOneSearch() => OnScreenThread(() =>
    {
        string a = $"a-{Guid.NewGuid():N}", b = $"b-{Guid.NewGuid():N}";
        var searches = new List<IList<string>>();
        Action<int, ImageSource>? deliver = null;
        var pending = new IconesPendentes(128, (paths, ready) => { searches.Add(paths); deliver = ready; });
        var arrived = new List<string>();
        var icon = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Pbgra32, null, new byte[4], 4);

        pending.Pedir(a, i => arrived.Add(i is null ? "1a vazio" : "1a"));
        pending.Pedir(b, i => arrived.Add(i is null ? "1b vazio" : "1b"));
        pending.Pedir(a.ToUpperInvariant(), i => arrived.Add(i is null ? "2a vazio" : "2a"));
        Assert.Empty(searches);                                  // quem pediu não esperou
        Pump();

        Assert.Equal(new[] { a, b }, Assert.Single(searches));
        deliver!(0, icon);
        deliver(1, null!);                                       // o Windows não tem ícone: avisa assim mesmo
        Assert.Equal(new[] { "1a", "2a", "1b vazio" }, arrived);

        pending.Pedir(a, _ => { });                              // a busca de mentira não guarda: pede de novo
        Pump();
        Assert.Equal(2, searches.Count);
    });

    [Fact]
    public void TheRealSearchDeliversAndTheSecondRequestIsImmediate() => OnScreenThread(() =>
    {
        var pending = new IconesPendentes(96);
        ImageSource? first = null, second = null;
        pending.Pedir(Environment.ProcessPath!, i => first = i);
        var limit = DateTime.UtcNow.AddSeconds(20);
        while (first is null && DateTime.UtcNow < limit) { Pump(); Thread.Sleep(10); }
        Assert.NotNull(first);
        pending.Pedir(Environment.ProcessPath!, i => second = i);
        Assert.Same(first, second);
    });

    [Fact]
    public void AnEmptyAnswerIsAskedOnceMore()
    {
        var icon = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Pbgra32, null, new byte[4], 4);
        int asked = 0;
        Assert.Same(icon, Icones.Carregar(() => ++asked == 1 ? null! : icon));      // o Windows falhou só na primeira
        Assert.Equal(2, asked);
        asked = 0;
        Assert.Null(Icones.Carregar(() => { asked++; return null!; }));             // sem ícone: não insiste para sempre
        Assert.Equal(2, asked);
        Assert.Null(Icones.Carregar(() => throw new FileNotFoundException()));
    }

    [Fact]
    public void EachStepGetsItsOwnTime()
    {
        long now = 0;
        var steps = new EtapasDaAbertura(() => now);
        now = 120; steps.Marcar("estilos");
        now = 1500; steps.Marcar("barra 1");
        Assert.Equal("Abertura em 1500 ms: estilos 120 ms, barra 1 1380 ms", steps.Texto);
    }

    [Fact]
    public void OnlyRealStallsAreReported()
    {
        long now = 0;
        var steps = new EtapasDaAbertura(() => now);
        now = 65; steps.Conferir(50);                            // atraso comum do relógio do Windows
        now = 65 + 50 + EtapasDaAbertura.ParadaMinimaMs - 1; steps.Conferir(50);
        Assert.Equal("Depois de abrir: nenhuma parada", steps.TextoDasParadas);
        now += 2700; steps.Conferir(50);
        Assert.Equal($"Depois de abrir: 1 parada(s): 2650 ms aos {now} ms", steps.TextoDasParadas);
    }
}
