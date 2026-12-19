using System;
using Microsoft.Win32;

namespace PerfilCerto.Core;

/// <summary>
/// O PerfilCerto só foi testado no ASUS TUF Gaming F16 FX608JHR. Ele grava na BIOS da ASUS (modo,
/// ventoinhas, modo Eco, limite de carga) e mexe nos clocks da placa; em outro notebook os mesmos
/// comandos podem significar outra coisa. Por isso, em qualquer outro modelo, nada é gravado: o
/// programa fica só com o monitor, o diagnóstico e os testes que só leem.
/// </summary>
public static class TestedModel
{
    public const string Model = "FX608JHR";
    public const string Name = "ASUS TUF Gaming F16 (FX608JHR)";

    public const string BlockedText =
        "Este notebook não é o " + Name + ", o único modelo em que o PerfilCerto foi testado. " +
        "Para não arriscar o seu hardware, aqui ele só mostra sensores e roda o diagnóstico: " +
        "não troca perfis, não mexe na BIOS, nas ventoinhas, na bateria nem nos clocks da placa.";

    private static bool? _current;

    /// <summary>"FX608JHR.312" (versão da BIOS) ou "ASUS TUF Gaming F16 FX608JHR_FX608JHR" (nome do produto).</summary>
    public static bool IsTested(string? biosVersion, string? productName) =>
        DriverUpdates.BiosAndModel(biosVersion).Model.Equals(Model, StringComparison.OrdinalIgnoreCase)
        || (productName ?? "").Contains(Model, StringComparison.OrdinalIgnoreCase);

    /// <summary>Se este PC é o modelo testado: só então o PerfilCerto grava alguma coisa.</summary>
    public static bool WritesAllowed => _current ??= Detect();

    private static bool Detect()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            bool ok = IsTested(key?.GetValue("BIOSVersion")?.ToString(), key?.GetValue("SystemProductName")?.ToString());
            if (!ok) Log.Info("Modelo não testado: o PerfilCerto fica só lendo sensores (nada é gravado)");
            return ok;
        }
        catch (Exception ex)
        {
            Log.Error("Não deu para ler o modelo do notebook: o PerfilCerto fica só lendo sensores", ex);
            return false;
        }
    }
}
