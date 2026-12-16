using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using PerfilCerto.App.Tray;
using PerfilCerto.Core;
using PerfilCerto.Hardware;

namespace PerfilCerto.App.UI;

public partial class MainWindow
{
    // -- bateria -----------------------------------------------------------------
    private bool _batteryUpdating;
    private bool? _chargeSupported;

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
        BtnFullOnce.Content = cfg.ChargeFullOnce ? "CANCELAR A CARGA COMPLETA" : "CARREGAR ATÉ 100% UMA VEZ";
        ChargeStatus.Text = !supported
            ? "Este notebook não tem o limite de carga da BIOS da ASUS."
            : cfg.ChargeFullOnce
                ? $"Carregando até 100% uma vez. Volta para {limit}% quando encher ou quando o notebook reiniciar."
                : limit is int l
                    ? $"Limite de {l}% ({Battery.PresetName(l)}). O PerfilCerto reaplica ao abrir, ao acordar, ao ligar ou tirar da tomada e ao desligar o Windows."
                    : "Nenhum limite escolhido: o PerfilCerto não mexe na carga (vale o que a BIOS ou o MyASUS deixaram).";
    }

    private async void Charge_Checked(object sender, RoutedEventArgs e)
    {
        if (_batteryUpdating || sender is not RadioButton { Tag: string tag } || !int.TryParse(tag, out int pct)) return;
        var asus = _app.Asus;
        bool ok = await Task.Run(() => Battery.SetLimit(asus, pct));
        RefreshBattery();
        if (!ok) ChargeStatus.Text = "A BIOS não aceitou o limite de carga.";
    }

    private async void FullOnce_Click(object sender, RoutedEventArgs e)
    {
        var asus = _app.Asus;
        bool on = !Config.Load().ChargeFullOnce;
        await Task.Run(() => Battery.FullOnce(asus, on));
        RefreshBattery();
    }

    private async void BatteryReport_Click(object sender, RoutedEventArgs e)
    {
        string file = System.IO.Path.Combine(Paths.DataDir, "relatorio-bateria.html");
        ChargeStatus.Text = "Gerando o relatório da bateria do Windows...";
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
        RefreshBattery();
        if (code != 0) ChargeStatus.Text = "O Windows não gerou o relatório da bateria.";
    }
}
