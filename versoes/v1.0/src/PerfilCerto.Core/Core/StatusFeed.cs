using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;

namespace PerfilCerto.Core;

/// <summary>
/// Canal de estado: o PerfilCerto publica o que ele já mede (perfil, bateria, sensores, testes)
/// para outros programas do usuário, como o MacShell, não medirem tudo de novo. Só sai dado: o
/// pipe é de mão única e ninguém consegue mandar comando por ele. Uma linha JSON por publicação
/// (ver StatusSnapshot e CANAL-DE-ESTADO.md). Quem conecta recebe a última na hora.
/// </summary>
public sealed class StatusFeed : IDisposable
{
    public static string PipeName { get; } = "PerfilCerto.estado." + UserSid();

    private readonly object _gate = new();
    private readonly List<(NamedPipeServerStream Pipe, StreamWriter Writer)> _clients = new();
    private readonly CancellationTokenSource _stop = new();
    private string? _last;

    /// <summary>O nome deste pipe: o de sempre, ou outro nos testes (dois canais nunca dividem o nome).</summary>
    public string Name { get; }

    private readonly TimeSpan _sendTimeout, _closeTimeout;

    /// <param name="sendTimeout">Quanto esperar por quem não lê (padrão: 2 s). Os testes esperam mais: com o
    /// computador do CI cheio, até uma escrita que cabe no pipe demora a ser confirmada.</param>
    /// <param name="closeTimeout">Quanto esperar o canal fechar (padrão: 3 s), pelo mesmo motivo.</param>
    public StatusFeed(string? name = null, TimeSpan? sendTimeout = null, TimeSpan? closeTimeout = null)
    {
        Name = name ?? PipeName;
        _sendTimeout = sendTimeout ?? TimeSpan.FromSeconds(2);
        _closeTimeout = closeTimeout ?? TimeSpan.FromSeconds(3);
    }

    public bool HasClients
    {
        get { lock (_gate) return _clients.Count > 0; }
    }

    private Thread? _accept;

    public void Start()
    {
        _accept = new Thread(AcceptLoop) { IsBackground = true, Name = "canal-estado" };
        _accept.Start();
    }

    /// <summary>Manda para todos. Quem não ler a tempo (programa travado) é desconectado.</summary>
    public void Publish(JsonObject snapshot)
    {
        string line = snapshot.ToJsonString();
        lock (_gate)
        {
            _last = line;
            for (int i = _clients.Count - 1; i >= 0; i--)
                if (!Send(_clients[i].Writer, line))
                {
                    Close(_clients[i].Pipe, _clients[i].Writer);
                    _clients.RemoveAt(i);
                }
        }
    }

    /// <summary>
    /// Fecha quem saiu ou travou. Primeiro o pipe (cancela uma escrita ainda pendente); o StreamWriter
    /// reclama ao fechar depois disso (pipe quebrado, escrita em andamento): não importa.
    /// </summary>
    private static void Close(NamedPipeServerStream pipe, StreamWriter writer)
    {
        pipe.Dispose();
        try { writer.Dispose(); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    private bool Send(StreamWriter writer, string line)
    {
        // 2 s: tempo de sobra para quem está lendo; quem travou é desconectado em vez de segurar os outros
        try { return writer.WriteLineAsync(line).Wait(_sendTimeout); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or AggregateException) { return false; }
    }

    private void AcceptLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try { pipe = CreatePipe(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Error("Canal de estado: não foi possível abrir o pipe", ex);
                if (_stop.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(10))) return;
                continue;
            }
            try { pipe.WaitForConnectionAsync(_stop.Token).GetAwaiter().GetResult(); }
            catch (Exception)
            {
                pipe.Dispose();
                return;
            }
            var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
            lock (_gate)
            {
                // Fechando: quem conectou agora não entra, senão ficaria aberto depois da limpeza
                if (!_stop.IsCancellationRequested && (_last is null || Send(writer, _last))) _clients.Add((pipe, writer));
                else Close(pipe, writer);
            }
        }
    }

    /// <summary>Só o próprio usuário lê (nada pela rede). Mão única: o PerfilCerto escreve, os outros leem.</summary>
    private NamedPipeServerStream CreatePipe()
    {
        var security = new PipeSecurity();
        using (var id = WindowsIdentity.GetCurrent())
            if (id.User is { } user)
                security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        return NamedPipeServerStreamAcl.Create(Name, PipeDirection.Out, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 64 * 1024, security);
    }

    private static string UserSid()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return id.User?.Value ?? "sem-usuario";
        }
        catch (Exception) { return "sem-usuario"; }
    }

    /// <summary>Ao voltar, não sobra nenhum pipe com este nome: a versão nova pode abrir o dela.
    /// Se o prazo estourar, fica no registro.</summary>
    public void Dispose()
    {
        _stop.Cancel();
        // É essa thread que fecha o pipe que esperava alguém conectar
        if (_accept?.Join(_closeTimeout) == false)
            Log.Info("Canal de estado: não fechou a tempo; a barra pode demorar a receber os dados da próxima abertura");
        lock (_gate)
        {
            foreach (var (pipe, writer) in _clients) Close(pipe, writer);
            _clients.Clear();
        }
    }
}

/// <summary>
/// A mensagem do canal de estado, versão 1. Campos que o PerfilCerto não sabe agora saem como
/// null (por exemplo, a GPU desligada no modo Eco não tem temperatura). Quem lê deve ignorar
/// campos que não conhece: versões novas só acrescentam.
/// </summary>
public static class StatusSnapshot
{
    public const int Version = 1;

    public static JsonObject Build(string programVersion, Reading? r, string? profile, string source, string? switching,
                                   string? test, (int? Percent, bool Ac, bool Charging) power, int? chargeLimit)
    {
        string gpuState = r is null ? "desconhecida" : r.GpuOff ? "desligada" : r.GpuTemp is null && r.GpuMhz is null ? "sem-leitura" : "ligada";
        return new JsonObject
        {
            ["v"] = Version,
            ["programa"] = "PerfilCerto",
            ["versao"] = programVersion,
            ["hora"] = (r?.Time ?? DateTime.Now).ToString("yyyy-MM-ddTHH:mm:ss"),
            ["perfil"] = profile,
            ["perfil_nome"] = profile is null ? null : ProfileNames.Label(profile, source),
            ["fonte"] = source,
            ["trocando_para"] = switching,
            ["teste"] = test,
            ["energia"] = new JsonObject
            {
                ["tomada"] = power.Ac, ["bateria"] = power.Percent, ["carregando"] = power.Charging, ["limite"] = chargeLimit,
            },
            ["cpu"] = new JsonObject
            {
                ["temp"] = r?.CpuTemp, ["uso"] = Round(r?.CpuUtil), ["mhz"] = r?.CpuMhz, ["w"] = Round(r?.CpuW),
            },
            ["gpu"] = new JsonObject
            {
                ["estado"] = gpuState, ["temp"] = r?.GpuTemp, ["uso"] = r?.GpuUtil, ["mhz"] = r?.GpuMhz, ["w"] = Round(r?.GpuW),
                ["vram_mb"] = r?.Vram?.UsedMb, ["vram_total_mb"] = r?.Vram?.TotalMb,
            },
            ["ventoinhas"] = new JsonObject { ["cpu"] = r?.FanCpuRpm, ["gpu"] = r?.FanGpuRpm },
            ["ram"] = new JsonObject { ["usada_mb"] = r?.Ram?.UsedMb, ["total_mb"] = r?.Ram?.TotalMb },
        };
    }

    private static double? Round(double? v) => v is double d ? Math.Round(d, 1) : null;
}
