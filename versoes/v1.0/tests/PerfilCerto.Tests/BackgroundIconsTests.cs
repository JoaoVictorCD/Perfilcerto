using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Media;
using System.Windows.Threading;
using MacShell;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>Os ícones do menu de apps chegam de outra thread, para a barra não engasgar ao abrir.</summary>
[Collection("Ícones")]        // o cache de ícones é de uma thread de tela só
public class BackgroundIconsTests
{
    /// <summary>Roda numa thread de tela própria e devolve o que chegou, em ordem.</summary>
    private static (List<(int Index, ImageSource? Icon)> Arrived, bool ReturnedFirst, bool SameThread, bool Finished) Load(string[] paths)
    {
        var arrived = new List<(int Index, ImageSource? Icon)>();
        bool returnedFirst = false, sameThread = true, finished = false;
        var screen = new Thread(() =>
        {
            int me = Environment.CurrentManagedThreadId;
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.BeginInvoke(() =>
            {
                Icones.ObterEmSegundoPlano(paths, 64,
                    (i, icon) =>
                    {
                        arrived.Add((i, icon));
                        sameThread &= Environment.CurrentManagedThreadId == me;
                    },
                    () =>
                    {
                        finished = true;
                        dispatcher.InvokeShutdown();
                    });
                returnedFirst = arrived.Count == 0 && !finished;
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        screen.SetApartmentState(ApartmentState.STA);
        screen.Start();
        Assert.True(screen.Join(TimeSpan.FromSeconds(30)), "O carregamento não terminou.");
        return (arrived, returnedFirst, sameThread, finished);
    }

    [Fact]
    public void EveryAppArrivesInOrderOnTheScreenThreadEvenWithoutAnIcon()
    {
        string missing = $@"C:\nao-existe-{Guid.NewGuid():N}\app.exe";
        string[] paths = { missing, Environment.ProcessPath!, missing + "2" };

        var (arrived, returnedFirst, sameThread, finished) = Load(paths);

        Assert.Collection(arrived,
            first => Assert.Equal((0, null), first),
            second =>
            {
                Assert.Equal(1, second.Index);
                Assert.True(second.Icon!.IsFrozen);        // sem isso, a tela não poderia usar a imagem
            },
            third => Assert.Equal((2, null), third));
        Assert.True(Icones.JaBuscado(missing, 64, out var none));        // o que não tem ícone não é buscado de novo
        Assert.Null(none);
        Assert.True(returnedFirst);        // quem pediu não espera
        Assert.True(sameThread);
        Assert.True(finished);
    }

    [Fact]
    public void AnEmptyListStillFinishes() => Assert.True(Load(Array.Empty<string>()).Finished);
}
