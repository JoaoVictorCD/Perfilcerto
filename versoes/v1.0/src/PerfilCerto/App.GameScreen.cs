using System.Windows.Media;
using PerfilCerto.App.UI;
using PerfilCerto.Core;

namespace PerfilCerto.App;

/// <summary>A tela do jogo (GameScreenHost): só existe se a pessoa a ligou em Personalização.</summary>
public partial class App
{
    private GameScreenHost? _gameScreen;

    internal string? GameScreenProblem => _gameScreen?.Problem;

    /// <summary>Lê as escolhas e abre, atualiza ou fecha. Chamado ao abrir o programa e a cada mudança nas opções.</summary>
    internal void ApplyGameScreen()
    {
        var options = GameScreenOptions.Read(Config.Load());
        if (_gameScreen is null)
        {
            if (!options.On(GameScreenOptions.Enabled)) return;
            _gameScreen = new GameScreenHost(Sensors, _agent is { } agent ? agent.Frames : null,
                                             () => (FontFamily)Resources["Mono"], options);
        }
        _gameScreen.Apply(options);
    }

    private void CloseGameScreen()
    {
        _gameScreen?.Dispose();
        _gameScreen = null;
    }
}
