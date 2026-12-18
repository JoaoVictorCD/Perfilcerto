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
    // -- diagnóstico ------------------------------------------------------------
    private DiagnosticReport? _diag;
    private string? _diagGroup;

    private static readonly (string Key, string Label)[] CapabilityLabels =
    {
        ("otimizacao_gpu", "Otimização da GPU"), ("limite_clock_gpu", "Limite de clock da GPU"), ("perfis_cpu", "Perfis de CPU"),
        ("monitor_cpu", "Monitor da CPU"), ("monitor_gpu", "Monitor da GPU"), ("temperatura_cpu", "Temperatura da CPU"),
        ("consumo_cpu", "Consumo da CPU"), ("asus_acpi", "Módulo ASUS"), ("asus_modos", "Modos da ASUS"),
        ("asus_eco_gpu", "Modo Eco da GPU"), ("bandeja", "Ícone na bandeja"), ("inicializacao", "Iniciar com o Windows"),
    };

    private void ShowDiagnostic(DiagnosticReport? r)
    {
        _diag = r;
        DiagRows.Children.Clear();
        _diagGroup = null;
        DiagCaps.Children.Clear();
        BtnDiagTxt.Visibility = r is null ? Visibility.Collapsed : Visibility.Visible;
        DiagCapsBox.Visibility = r is { Capabilities.Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        if (r is null)
        {
            DiagSummary.Text = "Nenhum diagnóstico rodado neste PC ainda.";
            return;
        }
        string when = DateTime.TryParse(r.Started, out var t) ? t.ToString("dd/MM/yyyy HH:mm") : r.Started;
        DiagSummary.Text = $"Último diagnóstico: {when}, versão {r.Version}. {r.Message}";
        foreach (var c in r.Checks) AddCheckRow(c);
        foreach (var (key, label) in CapabilityLabels)
        {
            if (!r.Capabilities.TryGetValue(key, out bool on)) continue;
            var tb = new TextBlock { FontSize = 12, Margin = new Thickness(0, 3, 0, 3) };
            tb.Inlines.Add(Table.Run(on ? "■ " : "□ ", on ? "Ok" : "Faint"));
            tb.Inlines.Add(Table.Run(label, on ? "Text" : "Dim"));
            DiagCaps.Children.Add(tb);
        }
    }

    private void AddCheckRow(Check c)
    {
        if (c.Grupo != _diagGroup)
        {
            _diagGroup = c.Grupo;
            DiagRows.Children.Add(new TextBlock
            {
                Text = c.Grupo.ToUpperInvariant(), Style = (Style)FindResource("PanelHead"),
                Margin = new Thickness(12, DiagRows.Children.Count == 0 ? 10 : 16, 12, 4),
            });
        }
        string brush = c.Estado switch { Check.Ok => "Ok", Check.Aviso => "Warn", Check.Falha => "Bad", _ => "Faint" };
        DiagRows.Children.Add(Table.Row(false, new[]
        {
            new Table.Cell(c.Estado.ToUpperInvariant(), 70, brush, Pixels: true, Bold: true),
            new Table.Cell(c.Nome, 230, "Text", Mono: false, Pixels: true, Wrap: true),
            new Table.Cell(c.Detalhe, 1, "Dim", Mono: false, Wrap: true),
        }));
    }

    private async void Diag_Click(object sender, RoutedEventArgs e)
    {
        if (_app.Optimizing)
        {
            DiagSummary.Text = "A otimização está rodando: rode o diagnóstico depois que ela terminar.";
            return;
        }
        BtnDiag.IsEnabled = false;
        BtnDiagTxt.Visibility = Visibility.Collapsed;
        DiagCapsBox.Visibility = Visibility.Collapsed;
        DiagRows.Children.Clear();
        _diagGroup = null;
        int n = 0;
        DiagSummary.Text = _app.Profiles.Switching ? "Esperando a troca de perfil terminar..." : $"Rodando... 0 de {Diagnostics.Count}";
        try
        {
            var r = await _app.RunDiagnostic(c =>
            {
                AddCheckRow(c);
                DiagSummary.Text = $"Rodando... {++n} de {Diagnostics.Count}" +
                                   (c.Nome == "Planos de energia" ? " (agora a CPU fica 8 s em carga total)" : "");
            });
            if (r is not null) ShowDiagnostic(r);
            else DiagSummary.Text = _app.Updating
                ? "Uma atualização está sendo baixada ou instalada: rode o diagnóstico depois que o programa reabrir."
                : "Não deu para começar: espere a pontuação ou a otimização terminar.";
        }
        catch (Exception ex)
        {
            Log.Error("Diagnóstico falhou", ex);
            DiagSummary.Text = $"O diagnóstico parou: {ex.Message}";
        }
        finally
        {
            BtnDiag.IsEnabled = true;
        }
    }

    private void DiagTxt_Click(object sender, RoutedEventArgs e)
    {
        if (_diag is not null && System.IO.File.Exists(_diag.TextFile))
            Process.Start(new ProcessStartInfo(_diag.TextFile) { UseShellExecute = true });
    }
}
