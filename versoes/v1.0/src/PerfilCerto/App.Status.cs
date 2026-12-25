using System;
using System.Threading;
using PerfilCerto.Core;

namespace PerfilCerto.App;

/// <summary>
/// O canal de estado (Core/StatusFeed): a cada 2 s, só enquanto algum programa estiver ouvindo,
/// publica a mesma leitura que o Monitor usa. Trocas de perfil e testes saem na hora.
/// </summary>
public partial class App
{
    private StatusFeed? _feed;
    private Timer? _feedTimer;
    private string? _switchingTo;

    private void StartStatusFeed()
    {
        _feed = new StatusFeed();
        _feed.Start();
        _feedTimer = new Timer(_ => PublishStatus(onlyIfListening: true), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
    }

    /// <summary>Publica agora (troca de perfil, começo e fim de teste) ou no ritmo do relógio.</summary>
    private void PublishStatus(bool onlyIfListening = true)
    {
        var feed = _feed;
        if (feed is null || (onlyIfListening && !feed.HasClients)) return;
        try
        {
            var reading = Sensors.Sample();
            var cfg = Config.Load();
            string? test = Optimizing ? "otimizacao" : Benchmarking ? "pontuacao" : Diagnosing ? "diagnostico" : Updating ? "atualizando" : null;
            feed.Publish(StatusSnapshot.Build(Version, reading, cfg.ActiveProfile, cfg.Source, _switchingTo, test,
                                              Battery.Quick(),
                                              Battery.LimitInForce(cfg.ChargeLimit, cfg.ChargeFullOnce, Battery.LimitProblem)));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Canal de estado: falha ao publicar", ex);
        }
    }

    private void StopStatusFeed()
    {
        _feedTimer?.Dispose();
        _feed?.Dispose();
    }
}
