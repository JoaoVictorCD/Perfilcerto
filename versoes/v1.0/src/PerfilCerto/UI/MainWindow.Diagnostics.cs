using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using PerfilCerto.Core;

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
        ClearCheckRows();
        DiagBox.Visibility = r is { Checks.Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        DiagCaps.Children.Clear();
        BtnDiagSend.Visibility = BtnDiagTxt.Visibility = r is null ? Visibility.Collapsed : Visibility.Visible;
        DiagCapsBox.Visibility = r is { Capabilities.Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        if (r is null)
        {
            DiagSummary.Text = "Nenhum diagnóstico rodado neste PC ainda.";
            return;
        }
        string when = Reports.When(r.Started);
        DiagSummary.Text = $"Último diagnóstico: {when}, versão {r.Version}. {r.Message}";
        ShowChecks(r.Checks);
        foreach (var (key, label) in CapabilityLabels)
        {
            if (!r.Capabilities.TryGetValue(key, out bool on)) continue;
            var tb = new TextBlock { FontSize = 12, Margin = new Thickness(0, 3, 0, 3) };
            tb.Inlines.Add(Table.Run(on ? "■ " : "□ ", on ? "Ok" : "Faint"));
            tb.Inlines.Add(Table.Run(label, on ? "Text" : "Dim"));
            DiagCaps.Children.Add(tb);
        }
    }

    private void ClearCheckRows()
    {
        DiagRows.Children.Clear();
        DiagRest.Children.Clear();
        DiagRestToggle.Visibility = Visibility.Collapsed;
        _diagGroup = null;
    }

    /// <summary>O que precisa de atenção aparece logo; o resto fica recolhido.</summary>
    private void ShowChecks(List<Check> checks)
    {
        var (problems, rest) = Check.Split(checks);
        DiagRows.Children.Add(new TextBlock
        {
            Text = problems.Count == 0 ? "Nenhum problema encontrado" : $"Precisa de atenção ({problems.Count})",
            Style = (Style)FindResource("PanelHead"),
        });
        foreach (var c in problems) DiagRows.Children.Add(CheckRow(c));
        if (rest.Count == 0) return;
        int ok = rest.Count(c => c.Estado == Check.Ok), other = rest.Count - ok;
        DiagRestToggle.Content = (ok == 1 ? "1 item certo" : $"{ok} itens certos") + (other > 0 ? $" e {other} sem resultado" : "");
        DiagRestToggle.Visibility = Visibility.Visible;
        foreach (var c in rest) AddCheckRow(DiagRest, c);
    }

    /// <summary>Uma linha com o título do grupo antes, quando ele muda.</summary>
    private void AddCheckRow(Panel rows, Check c)
    {
        if (c.Grupo != _diagGroup)
        {
            _diagGroup = c.Grupo;
            rows.Children.Add(new TextBlock
            {
                Text = c.Grupo, Style = (Style)FindResource("PanelHead"),
                Margin = new Thickness(14, rows.Children.Count == 0 ? 10 : 16, 14, 4),
            });
        }
        rows.Children.Add(CheckRow(c));
    }

    private static Border CheckRow(Check c)
    {
        string brush = c.Estado switch { Check.Ok => "Ok", Check.Aviso => "Warn", Check.Falha => "Bad", _ => "Faint" };
        return Table.Row(false, new[]
        {
            new Table.Cell(c.Estado.ToUpperInvariant(), 70, brush, Pixels: true, Bold: true),
            new Table.Cell(c.Nome, 230, "Text", Mono: false, Pixels: true, Wrap: true),
            new Table.Cell(c.Detalhe, 1, "Dim", Mono: false, Wrap: true),
        });
    }

    private async void Diag_Click(object sender, RoutedEventArgs e)
    {
        if (_app.Optimizing)
        {
            DiagSummary.Text = "A otimização está rodando: rode o diagnóstico depois que ela terminar.";
            return;
        }
        BtnDiag.IsEnabled = false;
        BtnDiagSend.Visibility = BtnDiagTxt.Visibility = Visibility.Collapsed;
        DiagCapsBox.Visibility = Visibility.Collapsed;
        ClearCheckRows();
        DiagBox.Visibility = Visibility.Visible;
        int n = 0;
        DiagSummary.Text = _app.Profiles.Switching ? "Esperando a troca de perfil terminar..." : $"Rodando... 0 de {Diagnostics.Count}";
        try
        {
            var r = await _app.RunDiagnostic(c =>
            {
                AddCheckRow(DiagRows, c);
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

    /// <summary>Cria o arquivo e abre a pasta com ele marcado. O programa não envia nada.</summary>
    private async void DiagSend_Click(object sender, RoutedEventArgs e)
    {
        if (_diag is not { } diagnostic) return;
        BtnDiagSend.IsEnabled = false;
        try
        {
            string file = await Task.Run(() => SendReport.Create(diagnostic));
            DiagSummary.Text = $"Relatório criado: {System.IO.Path.GetFileName(file)}. Dê uma olhada antes de enviar.";
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Relatório para enviar", ex);
            DiagSummary.Text = $"Não deu para criar o relatório: {ex.Message}. Rode o diagnóstico de novo e tente outra vez.";
        }
        finally
        {
            BtnDiagSend.IsEnabled = true;
        }
    }

    private void DiagTxt_Click(object sender, RoutedEventArgs e)
    {
        if (_diag is not null && System.IO.File.Exists(_diag.TextFile))
            Process.Start(new ProcessStartInfo(_diag.TextFile) { UseShellExecute = true });
    }
}
