using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using PerfilCerto.Core;
using Xunit;

namespace PerfilCerto.Tests;

public sealed class SendReportTests
{
    private static string Build(string log, string user = "maria", string machine = "PC-DA-MARIA") =>
        SendReport.Build(new DiagnosticReport("x", "1.0", "2026-12-30T10:00:00", "ok", "1 ok", new List<Check>
            {
                new() { Grupo = "Sistema", Nome = "Pasta de dados", Estado = Check.Ok, Detalhe = @"C:\Users\Maria\AppData\Local\PerfilCerto" },
            }, new Dictionary<string, bool>()),
            new[] { "Placa-mãe: ASUS PRIME B550M-A" }, new[] { ("Registro da janela", log) }, user, machine);

    [Fact]
    public void HasTheComputerTheDiagnosticAndTheLog()
    {
        string text = Build("2026-12-30 10:00:01 [v1 ERRO] sensor não respondeu");
        Assert.Contains("PRIME B550M-A", text);
        Assert.Contains("[   OK] Pasta de dados", text);
        Assert.Contains("sensor não respondeu", text);
    }

    [Fact]
    public void RemovesWhatIdentifiesThePersonOrTheDevice()
    {
        string text = Build(@"abriu c:\users\MARIA\Videos em PC-DA-MARIA para maria; {""p"":""C:\\Users\\Maria\\x""} " +
                            @"maria@exemplo.com S-1-5-21-111-222-333-1001 AA:BB:CC:DD:EE:FF USB\VID_0B05&PID_19B6\SERIE123 fim");
        foreach (string secret in new[] { "maria", "exemplo.com", "111-222", "AA:BB", "SERIE123" })
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("VID_0B05&PID_19B6", text);
        Assert.Contains("fim", text);
    }

    [Fact]
    public void ALogThatJustRolledOverStillBringsTheOldLines()
    {
        string dir = Directory.CreateTempSubdirectory("pc-test-").FullName;
        try
        {
            string file = Path.Combine(dir, "perfilcerto.log");
            File.WriteAllLines(file + ".1", Enumerable.Range(0, 2000).Select(i => $"antiga {i}"));
            File.WriteAllText(file, "nova");
            string[] lines = SendReport.Tail(file).Split(Environment.NewLine);
            Assert.Equal(1500, lines.Length);
            Assert.Equal(("antiga 1999", "nova"), (lines[^2], lines[^1]));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void AnAccountNamedAsusDoesNotEraseTheBrand()
    {
        string text = Build(@"C:\Users\asus\x", user: "asus", machine: "ASUS");
        Assert.Contains("ASUS PRIME", text);
        Assert.DoesNotContain(@"Users\asus", text);
    }
}
