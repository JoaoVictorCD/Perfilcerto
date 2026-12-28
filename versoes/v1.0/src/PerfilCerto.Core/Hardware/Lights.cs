using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Windows.Devices.Enumeration;
using Windows.Devices.Lights;

namespace PerfilCerto.Hardware;

/// <summary>
/// Os aparelhos com luz que o Windows 11 controla (Iluminação Dinâmica): teclado, mouse e outros. Só leitura: não abre
/// os aparelhos, porque o Windows entrega a luz ao programa em uso que os abre, e não grava nada.
/// </summary>
public static class Lights
{
    public const string SettingsPage = "ms-settings:personalization-lighting";

    /// <summary>A tela chegou ao Windows 11 22H2, na atualização de setembro de 2023.</summary>
    public const int MinBuild = 22621;

    // Não documentada pela Microsoft: lida só para mostrar. Sem ela, o estado vira "sem dado".
    private const string Key = @"Software\Microsoft\Lighting";

    private static readonly TimeSpan ListLimit = TimeSpan.FromSeconds(5);

    /// <param name="On">O que o Windows tem anotado; null = sem dado. O aparelho pode não ter obedecido.</param>
    public sealed record Device(string Name, bool? On, int? BrightnessPct);

    public static bool Supported => Environment.OSVersion.Version.Build >= MinBuild;

    /// <summary>Se a Iluminação Dinâmica está ligada no Windows; null = sem dado.</summary>
    public static bool? Enabled() => OnOff(Value(Key, "AmbientLightingEnabled"));

    /// <summary>Os aparelhos conectados agora. Lança TimeoutException se o Windows não responder em 5 s.</summary>
    public static async Task<List<Device>> ListAsync()
    {
        using var limit = new CancellationTokenSource(ListLimit);      // cancela a busca; WaitAsync cobre se ela ignorar
        DeviceInformationCollection found;
        try
        {
            found = await DeviceInformation.FindAllAsync(LampArray.GetDeviceSelector()).AsTask(limit.Token)
                                           .WaitAsync(ListLimit + TimeSpan.FromSeconds(1));
        }
        catch (OperationCanceledException ex) { throw new TimeoutException("O Windows não respondeu a tempo.", ex); }
        return found.Select(d =>
        {
            string key = $@"{Key}\Devices\{KeyName(d.Id)}";
            return new Device(DisplayName(d.Name, Environment.MachineName),
                              OnOff(Value(key, "AmbientLightingEnabled")), Percent(Value(key, "Brightness")));
        }).ToList();
    }

    /// <summary>O Windows guarda o ajuste de cada aparelho numa chave com o endereço dele, sem o \\?\ do começo.</summary>
    public static string KeyName(string deviceId) =>
        deviceId.StartsWith(@"\\?\", StringComparison.Ordinal) ? deviceId[4..] : deviceId;

    /// <summary>Às peças de dentro do notebook o Windows dá o nome do próprio computador.</summary>
    public static string DisplayName(string name, string machine) =>
        string.IsNullOrWhiteSpace(name) ? "Aparelho sem nome"
        : name.Equals(machine, StringComparison.OrdinalIgnoreCase) ? "Luz do próprio notebook" : name;

    /// <summary>O que o Windows tem anotado, não a luz real: em 28/12/2026 o teclado estava apagado com "ligado, 100%" aqui.</summary>
    public static string Describe(bool? enabled, Device d) =>
        enabled is null || d.On is null ? "SEM DADO"
        : enabled == false ? "OPÇÃO GERAL DESLIGADA"
        : d.On == false ? "DESLIGADO NO WINDOWS"
        : d.BrightnessPct is int pct ? $"LIGADO NO WINDOWS · {pct}%" : "LIGADO NO WINDOWS";

    public static bool? OnOff(object? value) => value switch { 0 => false, 1 => true, _ => null };

    public static int? Percent(object? value) => value is int v and >= 0 and <= 100 ? v : null;

    private static object? Value(string key, string name)
    {
        using var k = Registry.CurrentUser.OpenSubKey(key);
        return k?.GetValue(name);
    }
}
