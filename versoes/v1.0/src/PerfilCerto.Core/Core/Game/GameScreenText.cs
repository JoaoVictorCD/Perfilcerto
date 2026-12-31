using System;
using System.Collections.Generic;
using System.Globalization;

namespace PerfilCerto.Core;

public enum GameRowKind { Gpu, Cpu, Fps, Limit }

/// <summary>Uma linha da tela do jogo: o nome colorido e os valores em colunas.</summary>
public sealed record GameRow(GameRowKind Kind, string Label, params string[] Cells);

/// <summary>O texto da tela do jogo. Valor sem leitura vira "–", nunca zero.</summary>
public static class GameScreenText
{
    private const string None = "–";
    private static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");

    public static List<GameRow> Rows(GameScreenOptions options, Reading r, FrameNumbers? frames, string limit)
    {
        var rows = new List<GameRow>();
        if (options.On(GameScreenOptions.Gpu))
            rows.Add(r.GpuOff ? new(GameRowKind.Gpu, "GPU", "desligada")
                              : new(GameRowKind.Gpu, "GPU", Unit(r.GpuUtil, "%"), Unit(r.GpuTemp, "°C"), Unit(r.GpuW, "W"), Unit(r.GpuMhz, "MHz")));
        if (options.On(GameScreenOptions.Memory) && !r.GpuOff) rows.Add(new(GameRowKind.Gpu, "VRAM", Memory(r.Vram)));
        if (options.On(GameScreenOptions.Cpu))
            rows.Add(new(GameRowKind.Cpu, "CPU", Unit(r.CpuUtil, "%"), Unit(r.CpuTemp, "°C"), Unit(r.CpuW, "W"), Unit(r.CpuMhz, "MHz")));
        if (options.On(GameScreenOptions.Memory)) rows.Add(new(GameRowKind.Cpu, "RAM", Memory(r.Ram)));
        rows.Add(new(GameRowKind.Fps, "FPS", frames is null ? GameLimit.NoData : Whole(frames.Fps)));
        if (frames is not null)
        {
            rows.Add(new(GameRowKind.Fps, "1% lento", frames.LowFps is double low ? Whole(low) : "medindo..."));
            rows.Add(new(GameRowKind.Fps, "Quadro", frames.FrameMs.ToString("0.0", Br) + " ms"));
        }
        if (options.On(GameScreenOptions.Limit)) rows.Add(new(GameRowKind.Limit, "Limite", limit));
        return rows;
    }

    private static string Unit(double? value, string unit) => (value is double v ? Whole(v) : None) + " " + unit;

    private static string Whole(double value) => Math.Round(value).ToString("0", Br);

    private static string Memory((int UsedMb, int TotalMb)? m) =>
        m is { TotalMb: > 0 } v ? $"{(v.UsedMb / 1024.0).ToString("0.0", Br)} de {(v.TotalMb / 1024.0).ToString("0.0", Br)} GB" : None;
}
