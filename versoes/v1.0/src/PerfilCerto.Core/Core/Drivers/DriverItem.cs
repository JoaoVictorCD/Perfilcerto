using System;

namespace PerfilCerto.Core;

/// <summary>Um driver ou BIOS (da ASUS, ou do site de quem fabrica a peça), comparado com o instalado.</summary>
public sealed class DriverItem
{
    public string Category { get; init; } = "";
    public string Title { get; init; } = "";
    public string Version { get; init; } = "";
    public string Date { get; init; } = "";
    public string Url { get; init; } = "";
    public string[] HardwareIds { get; init; } = Array.Empty<string>();
    public string? Installed { get; set; }
    /// <summary>
    /// "nova", "em-dia"; ou, quando não há o que comparar: "sem-peca" (peça de outra versão do modelo,
    /// como Wi-Fi Intel num notebook com Wi-Fi Realtek), "loja" (app que a ASUS manda pela Microsoft
    /// Store, sem número de versão), "nao-detectado" (app da ASUS que não foi encontrado aqui) ou
    /// "sem-comparar" (firmware e o que não informa a versão instalada).
    /// </summary>
    public string Status { get; set; } = "sem-comparar";
    public bool IsBios { get; init; }
    /// <summary>De onde veio: ASUS, NVIDIA ou Intel.</summary>
    public string Source { get; init; } = "ASUS";
    /// <summary>Tamanho do download, quando o site informa ("1.04 GB").</summary>
    public string Size { get; init; } = "";
}
