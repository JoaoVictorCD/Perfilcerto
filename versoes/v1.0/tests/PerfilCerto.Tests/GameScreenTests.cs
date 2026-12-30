using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using PerfilCerto.Core;
using PerfilCerto.Core.Agent;
using PerfilCerto.Hardware;
using Xunit;

namespace PerfilCerto.Tests;

public class GameScreenTests
{
    private static readonly Guid Dxgi = new("ca11c036-0102-4a2d-a6ad-f03cfed5d3c9"), D3d9 = new("783aca0a-790e-4d7f-8451-aa850511c6b9");

    private static IEnumerable<long> Every(double ms, int count, long start = 1_000_000) =>
        Enumerable.Range(0, count).Select(i => start + (long)(i * ms * TimeSpan.TicksPerMillisecond));

    // -- contas ------------------------------------------------------------------------
    [Fact]
    public void SteadyFramesGiveTheExactFps()
    {
        var s = new FrameStats();
        s.Add(Every(10, 301));
        var n = s.Numbers()!;
        Assert.Equal(100, n.Fps, 3);
        Assert.Equal(10, n.FrameMs, 3);
        Assert.Equal(100, n.LowFps!.Value, 3);
    }

    [Fact]
    public void OneStutterShowsInTheLowAndNotOnlyInTheAverage()
    {
        var s = new FrameStats();
        var first = Every(10, 200).ToArray();
        s.Add(first);
        s.Add(Every(10, 100, first[^1] + 100 * TimeSpan.TicksPerMillisecond));       // um quadro de 100 ms no meio
        var n = s.Numbers()!;
        Assert.True(n.LowFps < 30, $"{n.LowFps}");
        Assert.Contains(n.RecentMs, ms => ms > 99);
    }

    [Fact]
    public void FewFramesGiveNoLow()
    {
        var s = new FrameStats();
        Assert.Null(s.Numbers());
        s.Add(Every(10, 1));
        Assert.Null(s.Numbers());                     // um quadro só não tem duração
        s.Add(Every(10, 50, 2_000_000));
        Assert.NotNull(s.Numbers());
        Assert.Null(s.Numbers()!.LowFps);
    }

    [Fact]
    public void BlocksOfFramesJoinWithoutAGapAndRepeatedTimesAreIgnored()
    {
        var all = Every(10, 200).ToArray();
        var s = new FrameStats();
        s.Add(all[..80]);
        s.Add(all[79..]);
        Assert.Equal(100, s.Numbers()!.Fps, 3);
        s.Reset();
        Assert.Null(s.Numbers());
    }

    [Fact]
    public void TheBusiestSurfaceWinsAndDrainForgets()
    {
        var log = new FrameLog();
        foreach (long t in new long[] { 30, 10, 20 }) log.Add(1, t);
        log.Add(2, 15);
        Assert.Equal([10, 20, 30], log.Drain());
        Assert.Empty(log.Drain());
        for (int i = 0; i < FrameLog.MaxFrames * 3; i++) log.Add(1, i);
        Assert.True(log.Drain().Length <= FrameLog.MaxFrames);
    }

    // -- o que limita --------------------------------------------------------------------
    [Theory]
    [InlineData(99, 0x0ul, 40.0, 87.0, "placa de vídeo")]
    [InlineData(99, 0x4ul, 40.0, 87.0, "placa, no limite de energia")]
    [InlineData(99, 0x24ul, 40.0, 87.0, "calor da placa")]
    [InlineData(80, 0x80ul, 40.0, 87.0, "energia do notebook")]
    [InlineData(60, 0x0ul, 95.0, 87.0, "processador (provável)")]
    [InlineData(60, 0x0ul, 95.0, 164.0, "tela (provável)")]
    [InlineData(60, 0x0ul, 40.0, 87.0, "jogo ou limite de FPS (provável)")]
    [InlineData(0, null, 99.0, 87.0, "placa dedicada sem uso")]
    [InlineData(null, null, 99.0, 87.0, GameLimit.NoData)]
    [InlineData(60, null, null, null, GameLimit.NoData)]
    public void SaysWhatLimits(int? gpu, ulong? reasons, double? core, double? fps, string expected) =>
        Assert.Equal(expected, GameLimit.Describe(new LimitInput(gpu, reasons, core, fps, 165, null)));

    [Fact]
    public void FullVideoMemoryIsAdded() =>
        Assert.Equal("placa de vídeo + memória da placa cheia", GameLimit.Describe(new LimitInput(99, 0, 10, 60, 165, (7900, 8151))));

    // -- eventos do Windows ----------------------------------------------------------------
    [Fact]
    public void ReadsThePresentOfBothSizesAndSkipsTheTest()
    {
        byte[] wide = [.. BitConverter.GetBytes(77ul), .. BitConverter.GetBytes(0u), 0, 0, 0, 0];
        byte[] narrow = [.. BitConverter.GetBytes(77u), .. BitConverter.GetBytes(0u)];
        byte[] test = [.. BitConverter.GetBytes(77ul), .. BitConverter.GetBytes(1u)];
        Assert.Equal(77ul, FrameTrace.Surface(Dxgi, 42, 0x40, wide));
        Assert.Equal(77ul, FrameTrace.Surface(Dxgi, 55, 0x40, wide));
        Assert.Equal(77ul, FrameTrace.Surface(D3d9, 1, 0x20, narrow));
        Assert.Null(FrameTrace.Surface(Dxgi, 42, 0x40, test));
        Assert.Null(FrameTrace.Surface(Dxgi, 43, 0x40, wide));
        Assert.Null(FrameTrace.Surface(D3d9, 42, 0x40, wide));
        Assert.Null(FrameTrace.Surface(Dxgi, 42, 0x40, wide.AsSpan(0, 8)));
    }

    [Fact]
    public void WindowsStructuresHaveTheOfficialSizes() => Assert.Equal((120, 448, 112, 48), FrameTrace.Sizes);

    // -- agente -----------------------------------------------------------------------------
    private sealed class FakeSource(int pid) : IFrameSource
    {
        public int Pid => pid;
        public bool Running { get; set; } = true;
        public bool Closed { get; private set; }
        public long[] Drain() => [1, 2];
        public void Dispose() => Closed = true;
    }

    [Fact]
    public void MeterFollowsTheProgramAndStopsAlone()
    {
        var now = new DateTime(2026, 12, 29);
        var opened = new List<FakeSource>();
        using var meter = new FrameMeter(pid => { opened.Add(new FakeSource(pid)); return opened[^1]; }, () => now);
        Assert.Equal([1, 2], meter.Read(10));
        meter.Read(10);
        Assert.Single(opened);
        meter.Read(20);
        Assert.True(opened[0].Closed);
        Assert.Equal(20, opened[1].Pid);
        now += FrameMeter.IdleLimit;
        meter.StopIfIdle();
        Assert.False(opened[1].Closed);
        now += TimeSpan.FromSeconds(1);
        meter.StopIfIdle();
        Assert.True(opened[1].Closed);
        meter.Read(20);
        Assert.Empty(meter.Read(0));
        Assert.True(opened[2].Closed);
    }

    [Fact]
    public void MeterWaitsBeforeTryingAgain()
    {
        var now = new DateTime(2026, 12, 29);
        int tries = 0;
        using var meter = new FrameMeter(_ => { tries++; throw new Win32Exception(5, "negado"); }, () => now);
        Assert.Throws<AgentException>(() => meter.Read(10));
        Assert.Equal("negado", Assert.Throws<AgentException>(() => meter.Read(10)).Message);
        Assert.Equal(1, tries);
        now += FrameMeter.RetryAfter;
        Assert.Throws<AgentException>(() => meter.Read(10));
        Assert.Equal(2, tries);
    }

    [Fact]
    public void MeterDoesNotReopenEverySecondWhenWindowsEndsTheSession()
    {
        var now = new DateTime(2026, 12, 29);
        var opened = new List<FakeSource>();
        using var meter = new FrameMeter(pid => { opened.Add(new FakeSource(pid)); return opened[^1]; }, () => now);
        meter.Read(10);
        opened[0].Running = false;
        Assert.Throws<AgentException>(() => meter.Read(10));
        Assert.Throws<AgentException>(() => meter.Read(10));
        Assert.Single(opened);
        now += FrameMeter.RetryAfter;
        Assert.Equal([1, 2], meter.Read(10));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(4, false)]
    [InlineData(-1, false)]
    [InlineData(5000, true)]
    public void AgentAcceptsOnlyAProgramNumber(int pid, bool ok) => Assert.Equal(ok, AgentPolicy.CheckFramesPid(pid) is null);

    // -- quando aparece ---------------------------------------------------------------------
    [Fact]
    public void AppearsInGamesAndWhereThePersonAsks()
    {
        var choice = new GameScreenChoice();
        Assert.True(choice.Wanted(10, () => true));
        Assert.False(choice.Wanted(20, () => false));
        Assert.False(choice.Wanted(Environment.ProcessId, () => true));
        choice.Toggle(shown: 10, shownIsGame: true, front: 10);                // escondeu no jogo: continua escondida ao voltar para ele
        Assert.False(choice.Wanted(10, () => true));
        Assert.Equal(10, choice.HiddenFor);
        Assert.True(choice.Wanted(30, () => true));
        choice.Toggle(shown: 0, shownIsGame: false, front: 20);                 // pediu num programa qualquer
        Assert.True(choice.Wanted(20, () => false));
        choice.Toggle(shown: 20, shownIsGame: false, front: 20);      // não é jogo: esconde sem precisar lembrar
        Assert.False(choice.Wanted(20, () => false));
        Assert.Equal(0, choice.HiddenFor);
    }

    [Fact]
    public async System.Threading.Tasks.Task ClosingDuringAReadingIsSafeAndLeavesNoData()
    {
        for (int i = 0; i < 20; i++)
        {
            var cpu = new CpuSensors(cores: true);
            var reading = System.Threading.Tasks.Task.Run(() => { for (int n = 0; n < 20; n++) { cpu.Sample(); cpu.BusiestCore(); } });
            cpu.Dispose();
            await reading;
            Assert.Null(cpu.BusiestCore());
            Assert.Equal((null, null, null), cpu.Sample());
        }
    }

    // -- opções e texto ------------------------------------------------------------------------
    private static Config TempConfig(string json)
    {
        string file = Path.Combine(Directory.CreateTempSubdirectory("pc-test-").FullName, "config.json");
        File.WriteAllText(file, json);
        return Config.Load(file);
    }

    [Fact]
    public void StartsTurnedOffAndIgnoresBadValues()
    {
        Assert.False(GameScreenOptions.Read(TempConfig("{}")).On(GameScreenOptions.Enabled));
        var odd = GameScreenOptions.Read(TempConfig("""{"tela_do_jogo":{"ligada":true,"canto":"meio","letra":"22"}}"""));
        Assert.False(odd.On(GameScreenOptions.Enabled));
        Assert.Equal(GameScreenOptions.TopLeft, odd[GameScreenOptions.Corner]);
        Assert.Equal("22", odd[GameScreenOptions.Size]);
        Assert.Equal(GameScreenOptions.TopLeft, GameScreenOptions.Read(TempConfig("""{"tela_do_jogo":5}"""))[GameScreenOptions.Corner]);
    }

    [Fact]
    public void WritesOnlyKnownChoices()
    {
        var cfg = TempConfig("{}");
        GameScreenOptions.Write(cfg, GameScreenOptions.Enabled, GameScreenOptions.Yes);
        Assert.True(GameScreenOptions.Read(cfg).On(GameScreenOptions.Enabled));
        Assert.Throws<ArgumentException>(() => GameScreenOptions.Write(cfg, GameScreenOptions.Corner, "meio"));
    }

    private static Reading Sample(int? gpuTemp = 71, bool off = false) =>
        new(DateTime.Now, 82, 42.4, 3900, 38.2, gpuTemp, 98, 2400, 95.3, off, null, null, (11469, 16117), (6246, 8151));

    [Fact]
    public void RowsShowNumbersAndNeverTurnMissingIntoZero()
    {
        var options = GameScreenOptions.Read(TempConfig("{}"));
        var rows = GameScreenText.Rows(options, Sample(gpuTemp: null), new FrameNumbers(86.6, 11.55, null, []), "placa de vídeo");
        Assert.Equal(["98 %", "– °C", "95 W", "2400 MHz"], rows[0].Cells);
        Assert.Equal("6,1 de 8,0 GB", rows[1].Cells[0]);
        Assert.Equal("87", rows.Single(r => r.Label == "FPS").Cells[0]);
        Assert.Equal("medindo...", rows.Single(r => r.Label == "1% lento").Cells[0]);
        var none = GameScreenText.Rows(options, Sample(off: true), null, GameLimit.NoData);
        Assert.Equal(GameLimit.NoData, none.Single(r => r.Label == "FPS").Cells[0]);
        Assert.Equal("desligada", none[0].Cells[0]);
        Assert.DoesNotContain(none, r => r.Label == "VRAM");
    }

    [Fact]
    public void StaysInsideTheMonitorInEveryCorner()
    {
        foreach (var (corner, _) in GameScreenOptions.All.Single(o => o.Key == GameScreenOptions.Corner).Choices)
        {
            var (x, y) = GameScreenLayout.Position((-2560, 100, 0, 1540), 300, 200, corner);      // monitor à esquerda do principal
            Assert.True(x >= -2560 && x + 300 <= 0 && y >= 100 && y + 200 <= 1540, corner);
        }
    }

    [Fact]
    public void GraphKeepsASingleSlowFrame()
    {
        double[] ms = [.. Enumerable.Repeat(10.0, 5000)];
        ms[2345] = 50;
        var points = GameScreenLayout.Graph(ms, 280, 40);
        Assert.Equal(280, points.Length);
        Assert.Equal(1, points.Count(p => p.Y == 0));
        Assert.All(points, p => Assert.InRange(p.Y, 0, 40));
    }
}
