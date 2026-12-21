using System;
using System.Collections.Generic;
using PerfilCerto.Core;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>O MacShell (PerfilCerto.Aparencia) lendo o canal de estado do PerfilCerto.</summary>
public class MacShellTests
{
    [Fact]
    public void ReadsWhatThePerfilCertoPublishes()
    {
        var reading = new Reading(DateTime.Now, 61, 12.5, 2100, 10.0, 54, 7, 1500, 9.5, false, 2300, 2400, (9000, 16000), (512, 8192));
        string line = StatusSnapshot.Build("1.0.0-alpha.41", reading, "economia", Config.SourceFactory, null, "pontuacao",
                                           (77, true, true), 80).ToJsonString();
        var e = global::MacShell.CanalPerfilCerto.Interpretar(line);
        Assert.NotNull(e);
        Assert.Equal("economia", e.Perfil);
        Assert.Equal("Economia (fábrica)", e.PerfilNome);       // chega com \u00E1 escapado
        Assert.Equal("pontuacao", e.Teste);
        Assert.True(e.Ocupado);
        Assert.Equal("ligada", e.GpuEstado);
        Assert.Equal(61.0, e.CpuTemp);
        Assert.Equal(54.0, e.GpuTemp);
        Assert.Equal(7.0, e.GpuUso);
        Assert.Equal(512.0, e.VramMb);
        Assert.Equal(8192.0, e.VramTotalMb);
        Assert.Equal(80.0, e.LimiteCarga);
        Assert.True((DateTime.Now - e.Recebido).TotalSeconds < 5);
    }

    [Fact]
    public void OldMessagesCountAsStaleAndJunkIsIgnored()
    {
        var old = StatusSnapshot.Build("x", new Reading(DateTime.Now.AddMinutes(-5), null, null, null, null, null, null, null, null, true,
                                                        null, null, null, null), null, "perfilcerto", null, null, (null, false, false), null);
        var e = global::MacShell.CanalPerfilCerto.Interpretar(old.ToJsonString());
        Assert.NotNull(e);
        Assert.True((DateTime.Now - e.Recebido).TotalMinutes > 4);
        Assert.Equal("desligada", e.GpuEstado);
        Assert.Null(e.GpuUso);
        Assert.Null(global::MacShell.CanalPerfilCerto.Interpretar("{\"v\":1,"));
        Assert.Null(global::MacShell.CanalPerfilCerto.Interpretar("não é json"));
        Assert.Null(global::MacShell.CanalPerfilCerto.Interpretar("{\"sem\":\"versao\"}"));
    }

    [Fact]
    public void SmallJsonReaderHandlesEscapesListsAndNumbers()
    {
        var d = (Dictionary<string, object>)global::MacShell.JsonSimples.Ler(
            "{ \"a\": \"x\\\"y\\\\z\\n\\u00e7\", \"b\": [1, -2.5e1, true, null], \"c\": {} }");
        Assert.Equal("x\"y\\z\nç", d["a"]);
        var b = (List<object>)d["b"];
        Assert.Equal(1.0, b[0]);
        Assert.Equal(-25.0, b[1]);
        Assert.Equal(true, b[2]);
        Assert.Null(b[3]);
        Assert.Empty((Dictionary<string, object>)d["c"]);
    }
}
