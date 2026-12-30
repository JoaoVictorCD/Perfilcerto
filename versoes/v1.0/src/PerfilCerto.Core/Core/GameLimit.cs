using System;

namespace PerfilCerto.Core;

/// <summary>O que se sabe no momento; null = sem leitura.</summary>
public sealed record LimitInput(int? GpuUtil, ulong? GpuReasons, double? BusiestCore, double? Fps, int RefreshHz,
                                (int UsedMb, int TotalMb)? Vram);

/// <summary>
/// O que está segurando o jogo, em palavras. A placa diz por conta própria quando se segura por calor ou
/// energia (motivos da NVML). Processador e limite de FPS são dedução, e por isso saem com "provável".
/// </summary>
public static class GameLimit
{
    // nvml.h, nvmlClocksEventReasons
    public const ulong PowerCap = 0x4, HardwareSlowdown = 0x8, SoftwareThermal = 0x20, HardwareThermal = 0x40, PowerBrake = 0x80;

    public const string NoData = "sem dado";
    /// <summary>A partir daqui a placa está ocupada o tempo todo, e é ela que dita o FPS.</summary>
    private const int GpuFull = 95;
    /// <summary>Abaixo disso o jogo roda na placa integrada (ou está parado), e a dedicada não explica o FPS.</summary>
    private const int GpuUnused = 5;
    /// <summary>Um núcleo quase cheio: o Windows troca a tarefa de núcleo, então ele raramente marca 100%.</summary>
    private const double CoreFull = 85;
    private const double VramFull = 0.95;
    /// <summary>O FPS preso na tela oscila pouco em volta dela.</summary>
    private const double RefreshMargin = 0.02;

    public static string Describe(LimitInput i)
    {
        string text = Main(i);
        bool vramFull = i.Vram is { TotalMb: > 0 } v && v.UsedMb >= v.TotalMb * VramFull;
        return vramFull ? text + " + memória da placa cheia" : text;
    }

    private static string Main(LimitInput i)
    {
        ulong reasons = i.GpuReasons ?? 0;
        if ((reasons & (SoftwareThermal | HardwareThermal)) != 0) return "calor da placa";
        if ((reasons & PowerBrake) != 0) return "energia do notebook";
        if ((reasons & HardwareSlowdown) != 0) return "proteção da placa";
        if (i.GpuUtil is not int gpu) return NoData;
        if (gpu >= GpuFull) return (reasons & PowerCap) != 0 ? "placa, no limite de energia" : "placa de vídeo";
        if (i.Fps is double fps && i.RefreshHz > 0 && Math.Abs(fps - i.RefreshHz) <= i.RefreshHz * RefreshMargin)
            return "tela (provável)";
        if (gpu < GpuUnused) return "placa dedicada sem uso";
        if (i.BusiestCore is >= CoreFull) return "processador (provável)";
        return i.Fps is null ? NoData : "jogo ou limite de FPS (provável)";
    }
}
