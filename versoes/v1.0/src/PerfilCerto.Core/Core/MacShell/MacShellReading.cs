using System;
using System.Collections.Generic;
using System.IO;

namespace PerfilCerto.Core;

/// <summary>
/// As opções do estilo Mac para mostrar na tela. Com o config.txt preso por outro programa, fica a última
/// leitura e o motivo: um erro aqui interromperia o desenho da aba e deixaria os botões desligados.
/// Só para mostrar: quem instala, desinstala ou grava lê o arquivo na hora.
/// </summary>
/// <param name="Problem">Por que a leitura falhou, para mostrar na tela; null = leitura de agora.</param>
public sealed record MacShellReading(IReadOnlyDictionary<string, string> Values, string? Video, string? Problem)
{
    /// <summary>Antes da primeira leitura: nada é dado como instalado.</summary>
    public static readonly MacShellReading None = new(new Dictionary<string, string>(), null, null);

    public static MacShellReading Load(MacShellReading last, string? file = null)
    {
        try
        {
            return new(MacShellSettings.Read(file), MacShellSettings.Video(file), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Estilo Mac: config.txt sem leitura", ex);
            return last with
            {
                Problem = $"Não deu para ler as opções do estilo Mac: {Files.Reason(ex)}. O que aparece aqui pode estar desatualizado. " +
                          "Feche o programa que usa o config.txt e abra esta parte de novo.",
            };
        }
    }

    /// <param name="running">O estilo Mac está ligado no PerfilCerto (Config.MacShell).</param>
    public bool Installed(string key, bool running) =>
        running && (key == MacShellFeatures.Video ? Video is not null : Values.TryGetValue(key, out var v) && v == "sim");
}
