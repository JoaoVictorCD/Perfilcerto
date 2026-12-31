using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using PerfilCerto.Core;

namespace PerfilCerto.App.UI;

/// <summary>Personalização, parte Recursos: instala e desinstala cada função (os cartões são de FeaturesPanel).</summary>
public partial class MainWindow
{
    /// <summary>O andamento de instalar ou desinstalar, em Recursos e em Estilo Mac.</summary>
    private void ShowFeatureStep(string message)
    {
        PartFeatures.Message = message;
        ShowMacShell(message);
    }

    private void ShowFeatures(string? message = null)
    {
        var cfg = Config.Load();
        _macShellReading = MacShellReading.Load(_macShellReading);
        // Com o MacShell.exe antigo aberto, primeiro passar para cá.
        string? locked = _macShellBusy ? "Espere terminar o que está em andamento."
            : !cfg.MacShell && MacShellHost.OldRunning ? "O MacShell.exe separado está aberto. Em Estilo Mac, use antes Passar para o PerfilCerto." : null;
        var states = MacShellFeatures.All.ToDictionary(f => f.Key,
            f => new FeaturesPanel.State(_macShellReading.Installed(f.Key, cfg.MacShell), locked));
        states[FeatureCatalog.Game] = new(GameScreenOptions.Read(cfg).On(GameScreenOptions.Enabled));
        PartFeatures.Show(states, _macShellReading.Problem);
        if (message is not null) PartFeatures.Message = message;
    }

    private void Feature_Options(string key) =>
        (key switch
        {
            MacShellFeatures.Video => TabWallpaper,
            FeatureCatalog.Game => TabGame,
            _ => TabMacBar,
        }).IsChecked = true;

    private async void Feature_Install(string key, bool shownInstalled)
    {
        try
        {
            if (key == FeatureCatalog.Game) ToggleGameScreen(shownInstalled);
            else await ToggleMacFeature(key, shownInstalled);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Recursos", ex);
            PartFeatures.Message = $"Não foi possível: {Files.Reason(ex)}.";
        }
    }

    /// <summary>O cartão estava desatualizado: o clique nunca faz o contrário do que o botão dizia.</summary>
    private void ShowOutdated() =>
        ShowFeatures("Este cartão estava desatualizado, e nada foi mexido. Confira a situação dele e clique de novo se quiser.");

    private void ToggleGameScreen(bool shownInstalled)
    {
        var cfg = Config.Load();
        bool on = !GameScreenOptions.Read(cfg).On(GameScreenOptions.Enabled);
        if (on == shownInstalled)
        {
            ShowOutdated();
            return;
        }
        GameScreenOptions.Write(cfg, GameScreenOptions.Enabled, on ? GameScreenOptions.Yes : GameScreenOptions.No);
        if (cfg.TrySave() is string problem)
        {
            ShowFeatures(problem);
            return;
        }
        Log.Info($"Tela do jogo: {(on ? "instalada" : "desinstalada")}");
        _app.ApplyGameScreen();
        ShowFeatures(on ? _app.GameScreenProblem ?? "Tela do jogo: instalada. Ela aparece sozinha quando um jogo abrir. Em jogos com anti-trapaça, confira antes as regras do jogo."
                        : "Tela do jogo: desinstalada. As suas escolhas ficaram guardadas.");
    }

    private async Task ShowMacShellMemory(bool enabled)
    {
        if (!enabled)
        {
            MacShellMemory.Text = "";
            return;
        }
        var (bar, video) = await Task.Run(MacShellHost.MemoryInUse);
        MacShellMemory.Text = MacShellHost.DescribeMemory(bar, video);
    }

    private async Task ToggleMacFeature(string key, bool shownInstalled)
    {
        if (_macShellBusy || Environment.ProcessPath is not string exe) return;
        bool installed = MacShellFeatures.Installed(key, Config.Load().MacShell);
        if (installed != shownInstalled)
        {
            ShowOutdated();
            return;
        }
        if (key == MacShellFeatures.Video && !installed)
        {
            await ChooseVideoWallpaper();               // instalar o papel animado é escolher o vídeo
            return;
        }
        string name = MacShellFeatures.All.First(f => f.Key == key).Name;
        _macShellBusy = true;
        string message;
        try
        {
            if (key == MacShellFeatures.Bar && !installed)
            {
                ShowFeatureStep(CheckingTaskbar);
                if (!await ConfirmTaskbar())
                {
                    _macShellBusy = false;
                    ShowFeatureStep($"{name}: cancelado. Nada mudou.");
                    return;
                }
            }
            ShowFeatureStep(installed ? $"Desinstalando: {name}..." : $"Instalando: {name}...");
            string? problem = await Task.Run(() => installed ? MacShellFeatures.Uninstall(exe, key) : MacShellFeatures.Install(exe, key));
            message = problem ?? (installed ? $"{name}: desinstalado. As suas escolhas ficaram guardadas." : $"{name}: instalado.");
            if (problem is null) Log.Info($"Estilo Mac: {name} {(installed ? "desinstalado" : "instalado")}");
            if (problem is null && installed && key == MacShellFeatures.Video) message = $"{name}: desinstalado. {await OfferVideoCopies()}";
            if (problem is null && installed && key == MacShellFeatures.Bar) message += WindowsTaskbar.AfterLeavingMac(await WindowsTaskbar.ReadAsync());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Estilo Mac", ex);
            message = $"Não foi possível: {Files.Reason(ex)}.";
        }
        await Task.Delay(1500);              // a barra leva um instante para pegar a trava de instância
        _macShellBusy = false;
        ShowFeatureStep(message);
    }

    private const string CheckingTaskbar = "Conferindo a barra de tarefas do Windows...";

    /// <summary>Com a barra de tarefas do Windows fora do topo, avisa antes de ativar a barra e o dock. false = cancelado.</summary>
    private async Task<bool> ConfirmTaskbar() =>
        await WindowsTaskbar.ReadAsync() == WindowsTaskbar.Edge.Top
        || new TaskbarNotice(_appearance) { Owner = this }.ShowDialog() == true;

    /// <summary>As cópias dos vídeos ocupam disco: pergunta antes de mandar para a Lixeira.</summary>
    private async Task<string> OfferVideoCopies()
    {
        var copies = await Task.Run(() => VideoCopies.List());
        if (copies.Length == 0) return "";
        double mb = copies.Sum(f => f.Length) / (1024.0 * 1024);
        string list = string.Join("\n", copies.Take(8).Select(f => f.Name)) + (copies.Length > 8 ? $"\ne mais {copies.Length - 8}" : "");
        var answer = MessageBox.Show(this, $"A pasta papeis-animados do MacShell tem vídeos que ocupam {mb:N0} MB:\n\n{list}\n\n" +
            "Mandar esses vídeos para a Lixeira? Se algum não couber nela, o Windows o apaga de vez. " +
            "Vai tudo o que está nessa lista: se algum vídeo só existe nessa pasta, guarde uma cópia antes.",
            "PerfilCerto", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return "As cópias dos vídeos continuam na pasta do MacShell.";
        int left = await Task.Run(() => VideoCopies.Recycle());
        return left == 0 ? "As cópias dos vídeos foram para a Lixeira."
                         : $"{left} de {copies.Length} cópias não foram para a Lixeira. Feche programas que usem os vídeos e apague pela pasta papeis-animados do MacShell.";
    }
}
