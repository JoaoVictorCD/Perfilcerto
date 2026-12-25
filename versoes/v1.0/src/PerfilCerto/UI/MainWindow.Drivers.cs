using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PerfilCerto.Core;
using PerfilCerto.Hardware;

namespace PerfilCerto.App.UI;

public partial class MainWindow
{
    // -- drivers -------------------------------------------------------------------
    private List<DriverItem>? _drivers;
    private bool _driversAll;

    private async void Drivers_Click(object sender, RoutedEventArgs e) => await CheckDrivers();

    /// <summary>Ao abrir a aba sem ter verificado nesta sessão: o resumo da última vez.</summary>
    private void ShowLastDriverCheck()
    {
        if (_drivers is not null || !BtnDrivers.IsEnabled) return;
        DriversStatus.Text = LastDriverCheck.Load(Config.Load())?.Describe() ?? "Ainda não verificado.";
    }

    private static void RememberDriverCheck(List<DriverItem> items)
    {
        try { LastDriverCheck.From(items, DateTime.Now).Save(Config.Load()); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            // A lista de agora aparece normalmente; só o resumo para a próxima abertura se perde.
            Log.Error("Drivers: não deu para guardar o resumo da verificação", ex);
        }
    }

    private async Task CheckDrivers(string? prefix = null)
    {
        BtnDrivers.IsEnabled = false;
        var (model, bios) = DriverUpdates.Current();
        DriversStatus.Text = $"Consultando a NVIDIA e a página de suporte da ASUS para o {model}...";
        try
        {
            _drivers = await DriverUpdates.CheckAsync();
            RememberDriverCheck(_drivers);
            int news = _drivers.Count(d => d.Status == "nova");
            int hidden = _drivers.Count(d => !Shown(d));
            var plan = DriverInstaller.Plan(_drivers);
            bool biosNew = _drivers.Any(d => d.IsBios && d.Status == "nova");
            DriversStatus.Text = (prefix ?? "") +
                (news == 0 ? "Tudo em dia. " : $"{news} {(news == 1 ? "atualização disponível" : "atualizações disponíveis")}" +
                    (biosNew ? " (a da BIOS é feita à mão). " : ". ")) +
                $"Modelo {model}, BIOS {bios}. Verificado às {DateTime.Now:HH:mm}." +
                (hidden > 0 ? $" {hidden} itens da lista da ASUS não se aplicam aqui (peça de outra versão do modelo, app da " +
                              "Microsoft Store ou app opcional não instalado): \"Mostrar também\" lista e explica cada um." : "") +
                Sources(_drivers);
            Log.Info($"Drivers: {news} atualizações disponíveis de {_drivers.Count} itens ({string.Join(", ", _drivers.GroupBy(d => d.Source).Select(g => $"{g.Key} {g.Count()}"))})");
            BtnDriversAll.Visibility = hidden > 0 ? Visibility.Visible : Visibility.Collapsed;
            BtnDriversUpdateAll.Visibility = plan.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            BtnDriversUpdateAll.Content = $"Atualizar tudo ({plan.Count})";
            RenderDrivers();
        }
        catch (Exception ex)
        {
            DriversStatus.Text = ex is System.Net.Http.HttpRequestException or TaskCanceledException
                ? Updater.Explain(ex)
                : $"Não foi possível verificar: {ex.Message}";
        }
        finally
        {
            BtnDrivers.IsEnabled = !_installingDrivers;
        }
    }

    /// <summary>Diz de onde veio o driver da placa NVIDIA (ou que ficou o da ASUS).</summary>
    private static string Sources(List<DriverItem> items) =>
        items.Any(d => d.Source == "NVIDIA")
            ? " Placa NVIDIA direto do site da NVIDIA; o resto, da ASUS."
            : " O site da NVIDIA não respondeu; a placa NVIDIA ficou com a versão da ASUS.";

    private static string? StatusTip(string status) => status switch
    {
        "loja" => "A ASUS manda este app pela Microsoft Store, sem número de versão: se ele estiver instalado, a própria loja o atualiza.",
        "sem-peca" => "A ASUS vende este modelo com peças diferentes (por exemplo, Wi-Fi Intel ou Realtek) e lista os drivers de todas. Este notebook não tem esta peça.",
        "nao-detectado" => "App opcional da ASUS que não está instalado neste notebook (ou foi instalado por fora, sem registro da ASUS).",
        _ => null,
    };

    /// <summary>Na lista curta: só o que dá para comparar com o instalado.</summary>
    private static bool Shown(DriverItem d) => d.Status is "nova" or "em-dia";

    private bool _installingDrivers;
    private CancellationTokenSource? _driversCts;

    private void DriversUpdateAll_Click(object sender, RoutedEventArgs e)
    {
        if (_drivers is not null) _ = InstallDrivers(DriverInstaller.Plan(_drivers));
    }

    private void DriversStop_Click(object sender, RoutedEventArgs e)
    {
        _driversCts?.Cancel();
        BtnDriversStop.IsEnabled = false;
        BtnDriversStop.Content = "Parando depois deste...";
    }

    private async Task InstallDrivers(List<DriverItem> plan)
    {
        if (plan.Count == 0 || _installingDrivers) return;
        string list = string.Join("\n", plan.Select((d, i) => $"{i + 1}. {d.Title} ({d.Installed ?? "?"} → {d.Version}, {d.Source}" +
                                                              (d.Size != "" ? $", {d.Size})" : ")")));
        var answer = MessageBox.Show(this,
            $"Instalar {(plan.Count == 1 ? "este driver" : $"estes {plan.Count} drivers")}, nesta ordem?\n\n{list}\n\n" +
            "Antes, o PerfilCerto cria um ponto de restauração do Windows. Cada instalador (da ASUS ou da NVIDIA) abre na tela: " +
            "siga até o fim e o próximo começa sozinho. Deixe o notebook na tomada. A BIOS não entra.",
            "PerfilCerto - drivers", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        _installingDrivers = true;
        _driversCts = new CancellationTokenSource();
        BtnDrivers.IsEnabled = BtnDriversUpdateAll.IsEnabled = false;
        BtnDriversStop.Visibility = Visibility.Visible;
        BtnDriversStop.IsEnabled = true;
        BtnDriversStop.Content = "Parar depois deste";
        DriversProgress.Visibility = Visibility.Visible;
        RenderDrivers();
        var lines = new List<string>();
        void Show(string current) => DriversProgress.Text = string.Join("\n", lines.Append(current).Where(x => x != ""));
        bool reboot = false;
        int okCount = 0;
        try
        {
            Show("Criando o ponto de restauração do Windows...");
            var point = await Task.Run(RestorePoint.Create);
            Log.Info($"Drivers: {point.Message}");
            if (!point.Ok)
            {
                var go = MessageBox.Show(this, point.Message + "\n\nContinuar mesmo assim?", "PerfilCerto - drivers",
                                         MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (go != MessageBoxResult.Yes)
                {
                    lines.Add("Cancelado: sem ponto de restauração.");
                    Show("");
                    return;
                }
            }
            lines.Add(point.Message);
            for (int i = 0; i < plan.Count; i++)
            {
                if (_driversCts.IsCancellationRequested)
                {
                    lines.Add($"Parado. Faltaram {plan.Count - i}.");
                    break;
                }
                var d = plan[i];
                string head = $"{i + 1}/{plan.Count}  {d.Title} {d.Version}";
                try
                {
                    string result = await DriverInstaller.InstallAsync(d,
                        st => Dispatcher.BeginInvoke(new Action(() => Show($"{head}: {st}"))), CancellationToken.None);
                    reboot |= result.Contains("reinício");
                    okCount++;
                    lines.Add($"{head}: {result}");
                }
                catch (Exception ex)
                {
                    Log.Error($"Drivers: {d.Title} falhou", ex);
                    lines.Add($"{head}: FALHOU ({(ex is System.Net.Http.HttpRequestException ? Updater.Explain(ex) : ex.Message)})");
                }
                Show("");
            }
        }
        catch (Exception ex)         // borda: ninguém espera esta tarefa, o erro sumiria
        {
            Log.Error("Drivers: a instalação parou", ex);
            lines.Add($"A instalação parou: {ex.Message} Tente de novo; o detalhe está no perfilcerto.log.");
        }
        finally
        {
            _installingDrivers = false;
            BtnDrivers.IsEnabled = true;
            RenderDrivers();             // religa os botões "Instalar" de cada linha
            BtnDriversStop.Visibility = Visibility.Collapsed;
            BtnDriversUpdateAll.IsEnabled = TestedModel.WritesAllowed;
        }
        Show("Conferindo as versões de novo...");
        await CheckDrivers($"{okCount} de {plan.Count} instalados. " +
                           (reboot || okCount > 0 ? "Reinicie o notebook para terminar. " : ""));
        Show("");
    }

    private void DriversAll_Click(object sender, RoutedEventArgs e)
    {
        _driversAll = !_driversAll;
        BtnDriversAll.Content = _driversAll ? "Esconder os que não se aplicam" : "Mostrar também os que não se aplicam";
        RenderDrivers();
    }

    private void RenderDrivers()
    {
        DriverRows.Children.Clear();
        if (_drivers is null) return;
        DriversBox.Visibility = Visibility.Visible;
        DriverRows.Children.Add(DriverRow(null));
        foreach (var d in _drivers.Where(d => _driversAll || Shown(d)))
            DriverRows.Children.Add(DriverRow(d));
    }

    private static readonly double[] DriverWidths = { 2.4, 0.7, 1.0, 1.0, 0.9, 1.0 };

    private Border DriverRow(DriverItem? d)
    {
        string[] texts = d is null
            ? new[] { "ITEM", "FONTE", "DISPONÍVEL", "INSTALADO", "DATA", "SITUAÇÃO" }
            : new[] { d.Title, d.Source, d.Version, d.Installed ?? "—", d.Date,
                      d.Status switch
                      {
                          "nova" => "NOVA VERSÃO", "em-dia" => "EM DIA", "loja" => "PELA LOJA",
                          "sem-peca" => "SEM ESSA PEÇA", _ => "NÃO INSTALADO",
                      } };
        string status = d?.Status switch { "nova" => "Warn", "em-dia" => "Ok", _ => "Faint" };
        var cells = new List<Table.Cell>();
        for (int i = 0; i < texts.Length; i++)
            cells.Add(new Table.Cell(texts[i], DriverWidths[i], i == 5 ? status : i == 0 ? "Text" : "Dim", Mono: i > 1,
                                     Tip: d is null ? null
                                         : i == 0 ? $"{d.Category}: {d.Title}" + (d.Size != "" ? $" ({d.Size})" : "") + $"\n{d.Url}"
                                         : i == 5 ? StatusTip(d.Status) : null));
        Button? action = null;
        if (d is { Status: "nova" } && DriverUpdates.IsOfficialUrl(d.Url))
        {
            // BIOS: só download, à mão. Driver: instala este pelo mesmo caminho do "Atualizar tudo".
            action = new Button
            {
                Content = d.IsBios ? "Baixar" : "Instalar", Style = (Style)FindResource("Btn"),
                Padding = new Thickness(8, 3, 8, 3), Tag = d, IsEnabled = !_installingDrivers,
            };
            action.Click += DriverDownload_Click;
        }
        return Table.Row(d is null, cells, action ?? (UIElement)new FrameworkElement());
    }

    private void DriverDownload_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DriverItem d } || !DriverUpdates.IsOfficialUrl(d.Url)) return;
        if (!d.IsBios)
        {
            _ = InstallDrivers(new List<DriverItem> { d });
            return;
        }
        {
            var answer = MessageBox.Show(this,
                $"Atualizar a BIOS ({d.Version}) é seguro pelo instalador da ASUS, desde que:\n\n" +
                "• o notebook fique na tomada, com a bateria acima de 20%;\n" +
                "• nada seja desligado ou fechado enquanto a atualização roda (o notebook reinicia sozinho).\n\n" +
                "Abrir o download oficial da ASUS no navegador?",
                "PerfilCerto - BIOS", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;
        }
        Log.Info($"Drivers: abrindo o download de {d.Title} {d.Version}");
        Process.Start(new ProcessStartInfo(d.Url) { UseShellExecute = true });
    }
}
