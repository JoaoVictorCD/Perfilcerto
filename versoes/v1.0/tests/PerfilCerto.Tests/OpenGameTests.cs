using System;
using System.Collections.Generic;
using MacShell;
using Xunit;

namespace PerfilCerto.Tests;

/// <summary>Reconhecer um jogo aberto, para pausar o papel animado.</summary>
public class OpenGameTests
{
    private static readonly HashSet<string> KnownToWindows =
        new(StringComparer.OrdinalIgnoreCase) { @"D:\Meus jogos\Jogo\jogo.exe" };

    [Theory]
    [InlineData(@"C:\Program Files (x86)\Steam\steamapps\common\Battlefield 2042\BF2042.exe")]
    [InlineData(@"E:\SteamLibrary\SteamApps\Common\Jogo\bin\x64\jogo.exe")]
    [InlineData(@"C:\Program Files\Epic Games\BlackMythWukong\b1\Binaries\Win64\b1-Win64-Shipping.exe")]
    [InlineData(@"C:\Program Files (x86)\Ubisoft\Ubisoft Game Launcher\games\Rainbow Six Siege\RainbowSix.exe")]
    [InlineData(@"d:\meus jogos\jogo\JOGO.exe")]                                            // só na lista do Windows
    public void Games(string exe) => Assert.True(Jogos.EhJogo(exe, KnownToWindows));

    [Theory]
    [InlineData(null)]                                                                       // o Windows não disse o caminho
    [InlineData("")]
    [InlineData(@"C:\Program Files (x86)\Steam\steam.exe")]
    [InlineData(@"C:\Program Files (x86)\Steam\steamapps\common\wallpaper_engine\wallpaper64.exe")]
    [InlineData(@"C:\Program Files\Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe")]
    [InlineData(@"C:\Program Files (x86)\Ubisoft\Ubisoft Game Launcher\UbisoftConnect.exe")]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe")]
    public void NotGames(string? exe) => Assert.False(Jogos.EhJogo(exe, KnownToWindows));

    private static readonly JanelaAberta Explorer = new() { Caminho = @"C:\Windows\explorer.exe" };
    private static readonly JanelaAberta Unknown = new() { Caminho = null };
    private static readonly JanelaAberta GameA = new() { Caminho = @"C:\Steam\steamapps\common\A\a.exe" };
    private static readonly JanelaAberta GameB = new() { Caminho = @"C:\Steam\steamapps\common\B\b.exe" };

    [Fact]
    public void TheGameCountsUntilItsWindowCloses()
    {
        var open = new HashSet<JanelaAberta>();
        var games = new Jogos(() => new HashSet<string>(), open.Contains);
        Assert.Null(games.Aberto(new[] { Unknown, Explorer }));
        open.Add(GameA);
        Assert.Equal(GameA.Caminho, games.Aberto(new[] { Unknown, Explorer, GameA }));
        Assert.Equal(GameA.Caminho, games.Aberto(new[] { Explorer }));             // em outra área de trabalho virtual
        open.Add(GameB);
        Assert.Equal(GameA.Caminho, games.Aberto(new[] { GameB, GameA }));         // trocar de janela não troca o jogo
        open.Remove(GameA);
        Assert.Equal(GameB.Caminho, games.Aberto(new[] { GameB }));
        open.Remove(GameB);
        Assert.Null(games.Aberto(new[] { Explorer }));
    }

    [Fact]
    public void TheWindowsListIsReadOnceAMinute()
    {
        int reads = 0;
        var games = new Jogos(() => { reads++; return KnownToWindows; }, _ => false);
        var game = new JanelaAberta { Caminho = @"D:\Meus jogos\Jogo\jogo.exe" };
        for (int i = 0; i < 5; i++) Assert.Equal(game.Caminho, games.Aberto(new[] { game }));
        Assert.Equal(1, reads);
    }

    [Fact]
    public void AnUnreadableWindowsListStillLeavesTheStoreFolders()
    {
        var games = new Jogos(() => throw new UnauthorizedAccessException(), _ => false);
        Assert.Equal(GameA.Caminho, games.Aberto(new[] { Explorer, GameA }));
    }

    [Fact]
    public void AnOpenGamePausesTheWallpaper()
    {
        var wallpaper = new PapelAnimado("nenhum.mp4", pausarNaBateria: false);
        Assert.NotEqual("jogo", wallpaper.MotivoParaPausar());
        wallpaper.DefinirJogo(GameA.Caminho);
        Assert.Equal("jogo", wallpaper.MotivoParaPausar());
        wallpaper.DefinirJogo(null);
        Assert.NotEqual("jogo", wallpaper.MotivoParaPausar());
    }
}
