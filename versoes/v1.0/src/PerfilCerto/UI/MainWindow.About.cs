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
    // -- aba Sobre: inicialização, atualizações ----------------------------
    private void RefreshAbout()
    {
        AboutText.Text =
            $"PerfilCerto {App.Version}: versão nativa em C# (WPF), com ícone na bandeja. Versão de teste (alpha).\n\n" +
            $"TESTADO SÓ NO {TestedModel.Name.ToUpperInvariant()}. Em outros ASUS ficam liberados só os perfis de fábrica e o " +
            "limite de carga; em outras marcas o programa só lê sensores e roda o diagnóstico. Ventoinhas, modo Eco e " +
            "clocks da placa só no modelo testado." +
            (TestedModel.WritesAllowed ? "" : $" Este notebook é outro modelo: {TestedModel.BlockedText}") + "\n\n" +
            "Monitor, troca de perfil (do PerfilCerto e de fábrica), modo Eco, otimização da GPU e curva da CPU, pontuação 3D " +
            "e teste de estresse, diagnóstico, limite de carga da bateria e drivers (placas de vídeo pela NVIDIA e pela Intel, o resto pela ASUS). Tudo fala direto com o Windows, " +
            "a BIOS e o driver, sem abrir nenhum programa.\n\n" +
            "Ainda só na versão Python (0.5.4): edição do perfil Manual. " +
            "As duas versões usam a mesma pasta de dados, mas não rodam ao mesmo tempo.\n\n" +
            "Software livre (GPL-3.0), sem garantia: use por sua conta e risco. Registro de eventos: perfilcerto.log na pasta de dados.";
        RefreshStartup();
    }

    // -- iniciar com o Windows ----------------------------------------------------
    private bool _startupOk;

    private void RefreshStartup(string? error = null)
    {
        string? self = Environment.ProcessPath;
        string? cmd = Startup.Command();
        _startupOk = self is not null && Startup.PointsTo(cmd, self);
        if (cmd is null)
        {
            StartupText.Text = "Desligado. Ligado, o PerfilCerto abre na bandeja ao entrar no Windows e aplica o último perfil, " +
                               "também na bateria e sem pedir confirmação de administrador.";
            BtnStartup.Content = "LIGAR";
        }
        else if (_startupOk)
        {
            StartupText.Text = "Ligado: ao entrar no Windows, esta versão abre na bandeja e aplica o último perfil.";
            BtnStartup.Content = "DESLIGAR";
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
        try
        {
            if (_startupOk)
            {
                Startup.Disable();
                Log.Info("Iniciar com o Windows: desligado");
            }
            else if (Environment.ProcessPath is string self)
            {
                Startup.Enable(self);
                Log.Info($"Iniciar com o Windows: ligado ({self})");
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
        {
            error = $"O Windows recusou ({ex.Message}).";
            Log.Error("Iniciar com o Windows falhou", ex);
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
