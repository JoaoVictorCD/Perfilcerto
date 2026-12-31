using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using static PerfilCerto.Core.WindowsTaskbar;

namespace PerfilCerto.Tests;

/// <summary>A posição da barra de tarefas do Windows e o que se diz dela ao ativar e desativar o estilo Mac.</summary>
public class WindowsTaskbarTests
{
    [Theory]
    [InlineData(0u, Edge.Left)]
    [InlineData(1u, Edge.Top)]
    [InlineData(2u, Edge.Right)]
    [InlineData(3u, Edge.Bottom)]
    [InlineData(4u, null)]
    [InlineData(uint.MaxValue, null)]
    public void TheWindowsNumberBecomesAnEdge(uint number, Edge? expected) => Assert.Equal(expected, FromWindows(number));

    [Theory]
    [InlineData(Edge.Bottom, "embaixo")]
    [InlineData(Edge.Left, "esquerda")]
    [InlineData(Edge.Right, "direita")]
    [InlineData(null, "não informou")]
    public void TheRefusalSaysWhereItIsAndWhatToDo(Edge? edge, string where)
    {
        string text = NotOnTop(edge);
        Assert.Contains(where, text);
        Assert.Contains("ative mesmo assim", text);
    }

    [Fact]
    public async Task AStuckExplorerIsNoAnswerInsteadOfAnEndlessWait()
    {
        using var release = new ManualResetEventSlim();
        Assert.Null(await ReadAsync(() => { release.Wait(); return Edge.Top; }, TimeSpan.FromMilliseconds(50)));
        release.Set();
        Assert.Equal(Edge.Top, await ReadAsync(() => Edge.Top, TimeSpan.FromSeconds(30)));
    }

    [Theory]
    [InlineData(Edge.Top, true)]
    [InlineData(Edge.Left, true)]
    [InlineData(null, false)]
    [InlineData(Edge.Bottom, false)]
    public void LeavingTheMacLookOnlySpeaksWhenThereIsSomethingToMoveBack(Edge? edge, bool speaks) =>
        Assert.Equal(speaks, AfterLeavingMac(edge).Contains("parte de baixo"));
}
