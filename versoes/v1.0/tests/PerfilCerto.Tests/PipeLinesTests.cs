using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using PerfilCerto.Core.Agent;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>A contagem de disputas é do processo inteiro: este teste roda sem outros ao mesmo tempo.</summary>
[CollectionDefinition(nameof(PipeLinesTests), DisableParallelization = true)]
public class PipeLinesCollection { }

/// <summary>As linhas do canal do agente, num pipe próprio do teste (não fala com o agente instalado).</summary>
[Collection(nameof(PipeLinesTests))]
public class PipeLinesTests
{
    private static (NamedPipeServerStream Server, NamedPipeClientStream Client) Pair()
    {
        string name = "PerfilCerto.teste." + Guid.NewGuid().ToString("N");
        var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0);
        var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.None);
        client.Connect(5000);
        server.WaitForConnection();
        return (server, client);
    }

    private static Thread Echo(NamedPipeServerStream server)
    {
        var t = new Thread(() =>
        {
            using (server)
            using (var lines = new PipeLines(server))
                while (lines.Read() is string line) lines.Write(line);
        }) { IsBackground = true };
        t.Start();
        return t;
    }

    [Fact]
    public void LinesComeAndGoWhole()
    {
        var (server, client) = Pair();
        var thread = Echo(server);
        using (client)
        {
            using var lines = new PipeLines(client);
            foreach (string text in new[] { "ção", "", new string('x', 100_000), "{\"op\":\"ola\"}" })
            {
                lines.Write(text);
                Assert.Equal(text, lines.Read());
            }
        }
        Assert.True(thread.Join(5000), "a leitura não terminou quando o outro lado fechou");
    }

    /// <summary>Cada disputa de trava deixa um Event aberto. Com ReadLine e WriteLine eram umas 40 em 100 pedidos.</summary>
    [Fact]
    public void WaitingForRequestsDoesNotPileUpHandles()
    {
        const int requests = 400;
        var (server, client) = Pair();
        Echo(server);
        using (client)
        {
            // Síncrono de propósito: do lado de cá não há disputa
            using var reader = new StreamReader(client);
            using var writer = new StreamWriter(client) { AutoFlush = true };
            long before = Monitor.LockContentionCount;
            for (int i = 0; i < requests; i++)
            {
                writer.WriteLine("abc");
                Assert.Equal("abc", reader.ReadLine());
                Thread.Sleep(2);            // o servidor precisa já estar esperando, como no agente de verdade
            }
            Assert.InRange(Monitor.LockContentionCount - before, 0, requests / 20);
        }
    }

    [Fact]
    public void ClosingTwiceOrWithTheOtherSideGoneDoesNotThrow()
    {
        var (server, client) = Pair();
        var lines = new PipeLines(server);
        client.Dispose();
        Assert.Null(lines.Read());
        Assert.Throws<IOException>(() => lines.Write("ninguém"));
        lines.Dispose();
        lines.Dispose();
    }
}
