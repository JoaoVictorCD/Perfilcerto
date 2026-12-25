using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using PerfilCerto.Core;

namespace PerfilCerto.App.UI;

public partial class MainWindow
{
    // -- bateria -----------------------------------------------------------------
    private bool _batteryUpdating;
    private bool? _chargeSupported;

    private string? _batteryProblem;     // fica até a próxima ação ou até reabrir a aba: a atualização de cada minuto não a apaga

    public async void RefreshBattery()
    {
        if (PageBattery.Visibility != Visibility.Visible) return;
        var asus = _app.Asus;
        _chargeSupported ??= await Task.Run(() => Battery.Supported(asus));
        var info = await Task.Run(Battery.Info);
        var cfg = Config.Load();

        string now = info.Percent is int p ? $"{p}%" : "—";
        string state = info.Charging ? "carregando" : info.OnAc ? "na tomada, sem carregar" : "na bateria";
        if (info.RateW is double r && r != 0) state += r > 0 ? $" a {r:0.0} W" : $", gastando {-r:0.0} W";
        BatteryNow.Text = $"{now}  ·  {state}";
        var health = new List<string>();
        if (info.FullMwh is int full && info.DesignMwh is int design)
            health.Add($"Saúde: carga total de {full / 1000.0:0.0} Wh, de {design / 1000.0:0.0} Wh de fábrica ({info.HealthPct:0}%)");
        if (info.Cycles is int c) health.Add($"{c} ciclos de carga");
        BatteryHealth.Text = health.Count > 0 ? string.Join(" · ", health) + "." : "O Windows não informou a saúde da bateria.";

        _batteryUpdating = true;
        bool supported = _chargeSupported == true;
        Charge60.IsEnabled = Charge80.IsEnabled = Charge100.IsEnabled = BtnFullOnce.IsEnabled = supported;
        int? limit = cfg.ChargeLimit;
        Charge60.IsChecked = limit == 60;
        Charge80.IsChecked = limit == 80;
        Charge100.IsChecked = limit == 100;
        _batteryUpdating = false;
        BtnFullOnce.Content = cfg.ChargeFullOnce ? "Cancelar a carga completa" : "Carregar até 100% uma vez";
        ShowCharge(_batteryProblem ?? (!supported
            ? "Este notebook não tem o limite de carga da BIOS da ASUS."
            : cfg.ChargeFullOnce
                ? $"Carregando até 100% uma vez. Volta para {limit}% quando encher ou quando o notebook reiniciar."
                : limit is int l
                    ? $"Limite de {l}% ({Battery.PresetName(l)}). O PerfilCerto reaplica ao abrir, ao acordar, ao ligar ou tirar da tomada e ao desligar o Windows."
                    : "Nenhum limite escolhido: o PerfilCerto não mexe na carga (vale o que a BIOS ou o MyASUS deixaram)."),
            warning: _batteryProblem is not null);
    }

    /// <summary>A linha sob o limite de carga: laranja quando algo não deu certo.</summary>
    private void ShowCharge(string text, bool warning = false)
    {
        ChargeStatus.Text = text;
        ChargeStatus.SetResourceReference(TextBlock.ForegroundProperty, warning ? "Warn" : "Dim");
    }

    private async void Charge_Checked(object sender, RoutedEventArgs e)
    {
        if (_batteryUpdating || sender is not RadioButton { Tag: string tag } || !int.TryParse(tag, out int pct)) return;
        var asus = _app.Asus;
        await ChangeCharge(() => Battery.SetLimit(asus, pct));
    }

    private async void FullOnce_Click(object sender, RoutedEventArgs e)
    {
        var asus = _app.Asus;
        bool on = !Config.Load().ChargeFullOnce;
        await ChangeCharge(() => Battery.FullOnce(asus, on));
    }

    private async Task ChangeCharge(Func<bool> change)
    {
        try { _batteryProblem = await Task.Run(change) ? null : "A BIOS não aceitou o limite de carga."; }
        catch (System.IO.IOException ex)
        {
            Log.Error("Limite de carga não gravado", ex);
            _batteryProblem = ex.Message;
        }
        RefreshBattery();
    }

    private async void BatteryReport_Click(object sender, RoutedEventArgs e)
    {
        string file = System.IO.Path.Combine(Paths.DataDir, "relatorio-bateria.html");
        ShowCharge("Gerando o relatório da bateria do Windows...");
        int code = await Task.Run(() =>
        {
            var psi = new ProcessStartInfo("powercfg", $"/batteryreport /output \"{file}\"")
            {
                CreateNoWindow = true, UseShellExecute = false,
            };
            using var p = Process.Start(psi)!;
            p.WaitForExit(30000);
            return p.HasExited ? p.ExitCode : -1;
        });
        if (code == 0 && System.IO.File.Exists(file))
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
        _batteryProblem = code != 0 ? "O Windows não gerou o relatório da bateria." : null;
        RefreshBattery();
    }
}
