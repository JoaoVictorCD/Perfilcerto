using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PerfilCerto.Core;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>Um erro que se repete não pode encher o registro e apagar o histórico.</summary>
public class RepeatedErrorsTests
{
    private static readonly DateTime Start = new(2026, 12, 21, 6, 30, 0);
    private readonly RepeatedErrors _errors = new();

    private bool Write(double seconds, string message = "Sensores", string cause = "falhou") =>
        _errors.ShouldWrite(message, new InvalidOperationException(cause), Start.AddSeconds(seconds));

    private List<string> Counts(double seconds, bool all = false, bool fileBusy = false)
    {
        var lines = new List<string>();
        _errors.WriteCounts(Start.AddSeconds(seconds), line => { lines.Add(line); return !fileBusy; }, all);
        return lines;
    }

    [Fact]
    public void OnlyTheFirstIsWrittenInFull()
    {
        Assert.True(Write(0));
        for (int i = 1; i <= 264; i++) Assert.False(Write(i * 0.045));
        Assert.Empty(Counts(12));
        Assert.Equal("Sensores (InvalidOperationException: falhou): o mesmo erro se repetiu 264 vez(es) desde 06:30:00",
            Assert.Single(Counts(60)));
        Assert.Empty(Counts(180));
    }

    [Fact]
    public void AnotherCauseOrPlaceIsAnotherError()
    {
        Assert.True(Write(0));
        Assert.True(Write(1, cause: "outra causa"));
        Assert.True(Write(2, message: "Canal"));
        Assert.True(_errors.ShouldWrite("Sensores", null, Start.AddSeconds(3)));
        Assert.False(Write(4));                          // alternar não faz o primeiro sair completo de novo
    }

    [Fact]
    public void TheSameTextFromAnotherPlaceIsAnotherError()
    {
        static Exception Here() { try { throw new InvalidOperationException("x"); } catch (Exception ex) { return ex; } }
        static Exception There() { try { throw new InvalidOperationException("x"); } catch (Exception ex) { return ex; } }
        Assert.True(_errors.ShouldWrite("Janela", Here(), Start));
        Assert.True(_errors.ShouldWrite("Janela", There(), Start));
        Assert.False(_errors.ShouldWrite("Janela", Here(), Start));
    }

    [Fact]
    public void AfterALongSilenceItIsWrittenInFullAgain()
    {
        Assert.True(Write(0));
        Assert.False(Write(599));
        Assert.Single(Counts(599 + 600));
        Assert.True(Write(599 + 600));
    }

    [Fact]
    public void ABusyFileDoesNotLoseTheCountNorTheFirstError()
    {
        Write(0);
        Write(1);
        Assert.Single(Counts(60, fileBusy: true));
        Assert.Single(Counts(61));
        _errors.Forget("Sensores", new InvalidOperationException("falhou"));
        Assert.True(Write(62));
    }

    [Fact]
    public void ClosingWritesWhatWasWaiting()
    {
        Write(0);
        Write(1);
        Assert.Empty(Counts(2));
        Assert.Single(Counts(2, all: true));
    }

    [Fact]
    public void TheLogFileGetsOneErrorAndOneCount()
    {
        string message = "Teste de repetição " + Guid.NewGuid();
        for (int i = 0; i < 50; i++) Log.Error(message, new InvalidOperationException("falhou"));
        Log.Flush();
        // Outros testes escrevem no mesmo registro ao mesmo tempo: a leitura não pode exigir o arquivo só para si
        using var log = new StreamReader(new FileStream(Paths.LogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        var lines = log.ReadToEnd().Split('\n').Where(l => l.Contains(message)).ToList();
        Assert.Equal(2, lines.Count);
        Assert.Contains("se repetiu 49 vez(es)", lines[1]);
    }
}
