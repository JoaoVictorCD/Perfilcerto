using System;
using System.IO;
using System.IO.Pipes;
using System.Text.Json.Nodes;
using PerfilCerto.Core;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>O canal de estado que outros programas (MacShell) leem.</summary>
public class StatusFeedTests
{
    private static Reading Sample(bool gpuOff) => new(
        new DateTime(2026, 12, 21, 10, 0, 0), 60, 15.24, 2057, 12.18,
        gpuOff ? null : 53, gpuOff ? null : 1, gpuOff ? null : 510, gpuOff ? null : 5.94, gpuOff,
        2400, gpuOff ? 0 : 2500, (10_600, 15_900), gpuOff ? null : (300, 8_192));

    /// <summary>Lê uma linha ou falha em 30 s (em vez de travar o teste para sempre).</summary>
    private static string ReadLine(StreamReader reader)
    {
        var t = System.Threading.Tasks.Task.Run(reader.ReadLine);
        Assert.True(t.Wait(TimeSpan.FromSeconds(30)), "nenhuma mensagem em 30 s");
        return t.Result!;
    }

    [Fact]
    public void SnapshotCarriesWhatTheMonitorShows()
    {
        var s = StatusSnapshot.Build("1.0.0-alpha.40", Sample(false), "equilibrado", "perfilcerto", null, null, (80, true, false), 80);
        Assert.Equal(1, (int)s["v"]!);
        Assert.Equal("equilibrado", (string)s["perfil"]!);
        Assert.Equal("Equilibrado", (string)s["perfil_nome"]!);
        Assert.Equal("2026-12-21T10:00:00", (string)s["hora"]!);
        Assert.True((bool)s["energia"]!["tomada"]!);
        Assert.Equal(80, (int)s["energia"]!["bateria"]!);
        Assert.Equal(15.2, (double)s["cpu"]!["uso"]!);
        Assert.Equal("ligada", (string)s["gpu"]!["estado"]!);
        Assert.Equal(53, (int)s["gpu"]!["temp"]!);
        Assert.Equal(2400, (int)s["ventoinhas"]!["cpu"]!);
        Assert.Null(s["teste"]);
    }

    [Fact]
    public void EcoModeSaysTheGpuIsOffAndFactoryProfilesAreLabeled()
    {
        var s = StatusSnapshot.Build("x", Sample(true), "economia", Config.SourceFactory, null, "pontuacao", (40, false, false), null);
        Assert.Equal("desligada", (string)s["gpu"]!["estado"]!);
        Assert.Null(s["gpu"]!["temp"]);
        Assert.Equal("Economia (fábrica)", (string)s["perfil_nome"]!);
        Assert.Equal("pontuacao", (string)s["teste"]!);
        Assert.Equal("desconhecida", (string)StatusSnapshot.Build("x", null, null, "perfilcerto", null, null, (null, false, false), null)["gpu"]!["estado"]!);
    }

    /// <summary>Ao atualizar, a versão nova abre o mesmo pipe. Se sobrar um da antiga, o Windows diz que o dono
    /// é o processo antigo, e o MacShell recusa a conexão (levava 20 s; medido em 25/12/2026).</summary>
    [Fact]
    public void NothingOfThePipeIsLeftAfterClosing()
    {
        for (int i = 0; i < 30; i++)
        {
            var feed = new StatusFeed("PerfilCerto.teste." + Guid.NewGuid().ToString("N"), closeTimeout: TimeSpan.FromSeconds(30));
            feed.Start();
            using (var client = new NamedPipeClientStream(".", feed.Name, PipeDirection.In)) client.Connect(30_000);
            feed.Dispose();
            // FirstPipeInstance: o Windows recusa se ainda existir algum com este nome
            using var next = new NamedPipeServerStream(feed.Name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.FirstPipeInstance);
        }
    }

    [Fact]
    public void ReadersGetTheLastMessageRightAwayAndThenEveryUpdate()
    {
        using var feed = new StatusFeed("PerfilCerto.teste." + Guid.NewGuid().ToString("N"), TimeSpan.FromSeconds(30));
        feed.Publish(new JsonObject { ["v"] = 1, ["n"] = 1 });
        feed.Start();
        using var client = new NamedPipeClientStream(".", feed.Name, PipeDirection.In);
        client.Connect(30_000);
        using var reader = new StreamReader(client);
        Assert.Equal(1, (int)JsonNode.Parse(ReadLine(reader))!["n"]!);
        for (int i = 0; i < 50 && !feed.HasClients; i++) System.Threading.Thread.Sleep(50);
        Assert.True(feed.HasClients);
        feed.Publish(new JsonObject { ["v"] = 1, ["n"] = 2 });
        Assert.Equal(2, (int)JsonNode.Parse(ReadLine(reader))!["n"]!);
    }

    [Fact]
    public void AReaderThatLeavesDoesNotBreakTheOthers()
    {
        using var feed = new StatusFeed("PerfilCerto.teste." + Guid.NewGuid().ToString("N"), TimeSpan.FromSeconds(30));
        feed.Publish(new JsonObject { ["v"] = 1, ["n"] = 0 });
        feed.Start();
        var gone = new NamedPipeClientStream(".", feed.Name, PipeDirection.In);
        gone.Connect(30_000);
        using var stays = new NamedPipeClientStream(".", feed.Name, PipeDirection.In);
        stays.Connect(30_000);
        using var reader = new StreamReader(stays);
        // Os dois só recebem a última mensagem depois de aceitos: lendo, nenhum dos dois fica de fora
        Assert.Equal(0, (int)JsonNode.Parse(ReadLine(new StreamReader(gone)))!["n"]!);
        Assert.Equal(0, (int)JsonNode.Parse(ReadLine(reader))!["n"]!);
        gone.Dispose();                                 // o MacShell antigo fechando
        for (int n = 1; n <= 3; n++)
        {
            feed.Publish(new JsonObject { ["v"] = 1, ["n"] = n });   // não pode lançar
            Assert.Equal(n, (int)JsonNode.Parse(ReadLine(reader))!["n"]!);
        }
    }
}

