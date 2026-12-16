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
    // -- aba Sobre: aparência, inicialização, atualizações ----------------------------
    private void RefreshAbout()
    {
        AboutText.Text =
            $"PerfilCerto {App.Version}: versão nativa em C# (WPF), com ícone na bandeja.\n\n" +
            "Monitor, troca de perfil (do PerfilCerto, de fábrica e Manual), modo Eco, otimização da GPU e curva da CPU, " +
            "diagnóstico, limite de carga da bateria e drivers da ASUS. Tudo fala direto com o Windows, a BIOS e o driver, " +
            "sem abrir nenhum programa.\n\n" +
            "Ainda só na versão Python (0.5.4): pontuação e edição do perfil Manual. " +
            "As duas versões usam a mesma pasta de dados, mas não rodam ao mesmo tempo.\n\n" +
            "Software livre (GPL-3.0). Registro de eventos: perfilcerto.log na pasta de dados.";
        ShowAppearance(Appearance.Load());
        RefreshStartup();
    }

    private bool _appearanceUpdating;

    private void ShowAppearance(Appearance a)
    {
        _appearanceUpdating = true;
        ThemeDark.IsChecked = !a.IsLight;
        ThemeLight.IsChecked = a.IsLight;
        DensityNormal.IsChecked = !a.Compact;
        DensityCompact.IsChecked = a.Compact;
        TextNormal.IsChecked = !a.LargeText;
        TextLarge.IsChecked = a.LargeText;
        if (AccentChoices.Children.Count == 0)
            foreach (var (key, name, _, _) in Appearance.Accents)
            {
                var rb = new RadioButton { Content = name.ToUpperInvariant(), Tag = key, GroupName = "accent", Style = (Style)FindResource("Seg") };
                rb.Click += Appearance_Click;
                AccentChoices.Children.Add(rb);
            }
        foreach (RadioButton rb in AccentChoices.Children) rb.IsChecked = (string)rb.Tag == a.Accent;
        _appearanceUpdating = false;
    }

    private void Appearance_Click(object sender, RoutedEventArgs e)
    {
        if (_appearanceUpdating) return;
        string accent = AccentChoices.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string
                        ?? Appearance.Default.Accent;
        var a = new Appearance(ThemeLight.IsChecked == true ? Appearance.Light : Appearance.Dark, accent,
                               DensityCompact.IsChecked == true, TextLarge.IsChecked == true);
        a.Save();
        ApplyAppearance(a);
        Log.Info($"Aparência: tema {a.Theme}, destaque {a.Accent}, {(a.Compact ? "compacto" : "normal")}, texto {(a.LargeText ? "maior" : "normal")}");
    }

    // -- iniciar com o Windows ----------------------------------------------------
    private bool _startupOk;

    private void RefreshStartup(string? error = null)
    {
        string? self = Environment.ProcessPath;
        string? cmd = Startup.Command();
        _startupOk = false;
        if (cmd is null)
        {
            StartupText.Text = "Desligado. Ligado, o PerfilCerto abre na bandeja ao entrar no Windows e aplica o último perfil, " +
                               "também na bateria e sem pedir confirmação de administrador.";
            BtnStartup.Content = "LIGAR";
        }
        else if (self is not null && Startup.PointsTo(cmd, self))
        {
            _startupOk = !Startup.HasBatteryOrTimeLimit();
            StartupText.Text = _startupOk
                ? "Ligado: ao entrar no Windows, esta versão abre na bandeja e aplica o último perfil."
                : "Ligado, mas com os padrões do Windows: não abre na bateria e fecha o programa depois de 3 dias.";
            BtnStartup.Content = _startupOk ? "DESLIGAR" : "CORRIGIR";
        }
        else
        {
            StartupText.Text = $"Ligado para outra versão: {cmd}";
            BtnStartup.Content = "ABRIR ESTA VERSÃO AO ENTRAR NO WINDOWS";
        }
        if (error is not null) StartupText.Text += "\n" + error;
    }

    private void Startup_Click(object sender, RoutedEventArgs e)
    {
        string? error = null;
        if (_startupOk)
        {
            Startup.Disable();
            Log.Info("Iniciar com o Windows: desligado");
        }
        else if (Environment.ProcessPath is string self)
        {
            error = Startup.Enable(self);
            Log.Info(error is null ? $"Iniciar com o Windows: ligado ({self})" : $"Iniciar com o Windows falhou: {error}");
        }
        RefreshStartup(error);
    }

    // -- atualizações -----------------------------------------------------------
    public void RefreshUpdate()
    {
        var info = _app.AvailableUpdate;
        UpdateStatusText.Text = $"Versão instalada: {App.Version}. {_app.UpdateStatus}";
        BtnUpdate.Visibility = info is null ? Visibility.Collapsed : Visibility.Visible;
        BtnUpdate.Content = info is null ? "" : $"ATUALIZAR PARA {info.Version}";
        ChipUpdate.Visibility = BtnUpdate.Visibility;
        ChipUpdate.Content = info is null ? "" : $"VERSÃO {info.Version} DISPONÍVEL";
        TokenState.Text = Updater.HasToken ? "Chave salva neste PC." : "Nenhuma chave salva.";
    }

    private void ChipUpdate_Click(object sender, RoutedEventArgs e) => NavAbout.IsChecked = true;

    private async void Check_Click(object sender, RoutedEventArgs e)
    {
        BtnCheck.IsEnabled = false;
        UpdateStatusText.Text = "Verificando...";
        await _app.CheckForUpdates();
        BtnCheck.IsEnabled = true;
    }

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        BtnUpdate.IsEnabled = BtnCheck.IsEnabled = false;
        var progress = new Progress<double>(f => UpdateStatusText.Text = $"Baixando... {f:P0}");
        string? error = await _app.InstallUpdate(progress);
        if (error is not null)
        {
            UpdateStatusText.Text = error;
            BtnUpdate.IsEnabled = BtnCheck.IsEnabled = true;
        }
    }

    private async void SaveToken_Click(object sender, RoutedEventArgs e)
    {
        Updater.SaveToken(TokenBox.Password);
        TokenBox.Clear();
        RefreshUpdate();
        UpdateStatusText.Text = "Chave salva. Verificando...";
        await _app.CheckForUpdates();
    }

    private void DeleteToken_Click(object sender, RoutedEventArgs e)
    {
        Updater.DeleteToken();
        RefreshUpdate();
    }

    private void OpenData_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Paths.DataDir}\"") { UseShellExecute = true });
}
