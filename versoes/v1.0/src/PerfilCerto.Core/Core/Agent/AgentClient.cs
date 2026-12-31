using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using PerfilCerto.Hardware;

namespace PerfilCerto.Core.Agent;

/// <summary>
/// A janela (sem administrador) falando com o agente. Faz as mesmas chamadas que as classes de
/// Hardware fariam com administrador (ver Elevation). Uma chamada de cada vez; se o agente
/// reiniciar no meio, conecta de novo uma vez e repete o pedido.
/// </summary>
public sealed class AgentClient : IAcpiPort, IGpuClockWriter, ISystemWriter, IDisposable
{
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(60);
    /// <summary>Até 9 serviços, 10 s para cada um parar ou abrir.</summary>
    private static readonly TimeSpan ServicesTimeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan UpdateTimeout = TimeSpan.FromMinutes(10);

    private readonly object _gate = new();
    private Connection? _conn;
    private static readonly TimeSpan FramesTimeout = TimeSpan.FromSeconds(10);
    private readonly object _framesGate = new();
    private Connection? _framesConn;

    private AgentClient(Connection conn, string version)
    {
        _conn = conn;
        Version = version;
    }

    /// <summary>A versão do agente que respondeu.</summary>
    public string Version { get; }

    /// <summary>Conecta ao agente que já está rodando; null se ele não responder a tempo.</summary>
    public static AgentClient? TryConnect(int timeoutMs)
    {
        var conn = Connection.Open(timeoutMs);
        if (conn is null) return null;
        try
        {
            var hello = conn.Send(AgentProtocol.Request(AgentProtocol.Hello), null, CallTimeout);
            return new AgentClient(conn, (string?)hello["versao"] ?? "?");
        }
        catch (Exception ex) when (ex is IOException or AgentException or OperationCanceledException)
        {
            conn.Dispose();
            return null;
        }
    }

    /// <summary>Espera o agente aparecer (ele acabou de ser aberto pela tarefa agendada).</summary>
    public static AgentClient? WaitFor(TimeSpan max)
    {
        var until = DateTime.UtcNow + max;
        do
        {
            if (TryConnect(1000) is { } c) return c;
            Thread.Sleep(300);
        } while (DateTime.UtcNow < until);
        return null;
    }

    /// <summary>O agente baixa, confere e instala a versão nova; devolve o .exe para abrir.
    /// Usa uma conexão só sua: o download não trava as leituras do Monitor.</summary>
    public static (string Exe, string? Version) Update(Action<double> progress)
    {
        using var conn = Connection.Open(5000) ?? throw new AgentException("O agente do PerfilCerto não respondeu.");
        var reply = conn.Send(AgentProtocol.Request(AgentProtocol.Update), progress, UpdateTimeout);
        return Installed(reply);
    }

    /// <summary>O agente instala a mais nova na hora do clique, que pode ser outra que não a anunciada antes na tela.</summary>
    public static (string Exe, string? Version) Installed(JsonObject reply) =>
        ((string?)reply["exe"] ?? throw new AgentException("O agente não informou o programa novo."), (string?)reply["versao"]);

    /// <summary>Pede para o agente encerrar (a janela está saindo).</summary>
    public void Quit()
    {
        try { Call(AgentProtocol.Request(AgentProtocol.Quit), retry: false); }
        catch (Exception ex) when (ex is IOException or AgentException or OperationCanceledException) { }
    }

    // -- IAcpiPort ------------------------------------------------------------------
    public byte[] Call(byte[] request)
    {
        var reply = Call(AgentProtocol.Request(AgentProtocol.Acpi, new JsonObject { ["b"] = Convert.ToBase64String(request) }));
        return Convert.FromBase64String((string)reply["b"]!);
    }

    // -- IGpuClockWriter --------------------------------------------------------------
    public void SetOffset(int clockType, int mhz) =>
        Call(AgentProtocol.Request(AgentProtocol.Offset, new JsonObject { ["t"] = clockType, ["v"] = mhz }));

    public void LockMaxClock(int maxMhz) =>
        Call(AgentProtocol.Request(AgentProtocol.Lock, new JsonObject { ["v"] = maxMhz }));

    public void ResetLockedClock() => Call(AgentProtocol.Request(AgentProtocol.Unlock));

    // -- ISystemWriter ----------------------------------------------------------------
    public bool PowerActivate(Guid scheme) =>
        (bool)Call(AgentProtocol.Request(AgentProtocol.PlanActivate, new JsonObject { ["g"] = scheme.ToString() }))["r"]!;

    public bool PowerWrite(Guid scheme, Guid setting, int value) =>
        (bool)Call(AgentProtocol.Request(AgentProtocol.PlanWrite,
            new JsonObject { ["g"] = scheme.ToString(), ["s"] = setting.ToString(), ["v"] = value }))["r"]!;

    public Guid? PowerCreate(string name) =>
        Guid.TryParse((string?)Call(AgentProtocol.Request(AgentProtocol.PlanCreate, new JsonObject { ["nome"] = name }))["g"],
            out var g) ? g : null;

    /// <summary>Conexão só sua e sem repetir: em 30/12/2026 a busca prendeu, o pedido repetido prendeu também, e as
    /// leituras da BIOS esperaram 2 minutos atrás deles. Quem limita o tempo é o agente.</summary>
    public RescanResult RescanDevices()
    {
        try { return (RescanResult)(int)CallApart(AgentProtocol.Request(AgentProtocol.Rescan), CallTimeout)["r"]!; }
        catch (Exception ex) when (ex is IOException or AgentException or OperationCanceledException)
        {
            Log.Error("Agente: procurar hardware ficou sem resposta", ex);
            return RescanResult.Failed;
        }
    }

    // Sem repetir: se a resposta se perder, a placa não é reiniciada duas vezes.
    public GpuRestart RestartGpu() =>
        (GpuRestart)(int)Call(AgentProtocol.Request(AgentProtocol.GpuRestart), retry: false)["r"]!;

    public void NvServicesStop() => Call(AgentProtocol.Request(AgentProtocol.ServicesStop));

    public void NvServicesRestart() => Call(AgentProtocol.Request(AgentProtocol.ServicesRestart));

    public Dictionary<string, int> AsusServicesDisable() =>
        CallServices(AgentProtocol.Request(AgentProtocol.AsusDisable))["antes"]!.AsObject()
            .ToDictionary(kv => kv.Key, kv => (int)kv.Value!);

    public void AsusServicesRestore(IReadOnlyDictionary<string, int> before)
    {
        var map = new JsonObject();
        foreach (var (name, start) in before) map[name] = start;
        CallServices(AgentProtocol.Request(AgentProtocol.AsusRestore, new JsonObject { ["antes"] = map }));
    }

    private static JsonObject CallServices(JsonObject request)
    {
        try { return CallApart(request, ServicesTimeout); }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            Log.Error("Agente: o pedido dos serviços da ASUS ficou sem resposta", ex);
            throw new AgentException("o agente do PerfilCerto não respondeu. Confira a lista acima e tente de novo.");
        }
    }

    public void MachineValue(string subKey, string name, int? value) =>
        Call(AgentProtocol.Request(AgentProtocol.MachineValue, new JsonObject { ["chave"] = subKey, ["nome"] = name, ["valor"] = value }));

    public RestorePointResult CreateRestorePoint()
    {
        var reply = CallApart(AgentProtocol.Request(AgentProtocol.RestorePoint), RestorePoint.Limit);
        return new RestorePointResult((bool)reply["r"]!, (string)reply["texto"]!);
    }

    /// <summary>As horas dos quadros do programa desde o pedido anterior (0 = parar de medir). O agente para sozinho
    /// se os pedidos pararem. Conexão só sua, aberta enquanto mede: trocar de jogo não segura as leituras da BIOS nem
    /// a troca de perfil. Sem repetir: a próxima leitura vem em 1 segundo.</summary>
    public long[] Frames(int pid)
    {
        lock (_framesGate)
        {
            if (pid == 0 && _framesConn is null) return [];
            _framesConn ??= Connection.Open(1000) ?? throw new AgentException("O agente do PerfilCerto não respondeu.");
            try
            {
                var reply = _framesConn.Send(AgentProtocol.Request(AgentProtocol.Frames, new JsonObject { ["pid"] = pid }), null, FramesTimeout);
                if (pid == 0) CloseFrames();
                return reply["t"]!.AsArray().Select(t => (long)t!).ToArray();
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
            {
                CloseFrames();
                throw new AgentException($"O agente do PerfilCerto não respondeu ({ex.Message}).");
            }
        }
    }

    private void CloseFrames()
    {
        _framesConn?.Dispose();
        _framesConn = null;
    }

    /// <summary>Um pedido que pode demorar: conexão só sua, para não travar as leituras do Monitor. Sem repetir.</summary>
    private static JsonObject CallApart(JsonObject request, TimeSpan timeout)
    {
        using var conn = Connection.Open(5000) ?? throw new AgentException("O agente do PerfilCerto não respondeu.");
        return conn.Send(request, null, timeout);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _conn?.Dispose();
            _conn = null;
        }
        if (!Monitor.TryEnter(_framesGate, 1000)) return;      // pedido em curso: a conexão fecha com o programa
        try { CloseFrames(); }
        finally { Monitor.Exit(_framesGate); }
    }

    private JsonObject Call(JsonObject request, bool retry = true)
    {
        lock (_gate)
        {
            for (int attempt = 1; ; attempt++)
            {
                _conn ??= Connection.Open(5000) ?? throw new AgentException("O agente do PerfilCerto não está rodando.");
                try
                {
                    return _conn.Send(request, null, CallTimeout);
                }
                catch (Exception ex) when (retry && attempt == 1 && ex is IOException or OperationCanceledException)
                {
                    Log.Info($"Agente: conexão perdida ({ex.Message}); conectando de novo");
                    _conn.Dispose();
                    _conn = null;
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException)
                {
                    _conn?.Dispose();
                    _conn = null;
                    throw new AgentException($"O agente do PerfilCerto não respondeu ({ex.Message}).");
                }
            }
        }
    }

    /// <summary>Um pipe aberto e conferido: do outro lado está o mesmo .exe.</summary>
    private sealed class Connection : IDisposable
    {
        private readonly NamedPipeClientStream _pipe;
        private readonly StreamReader _reader;
        private readonly StreamWriter _writer;

        private Connection(NamedPipeClientStream pipe)
        {
            _pipe = pipe;
            _reader = new StreamReader(pipe, new UTF8Encoding(false));
            _writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
        }

        public static Connection? Open(int timeoutMs)
        {
            var pipe = new NamedPipeClientStream(".", AgentProtocol.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                pipe.Connect(timeoutMs);
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
            {
                pipe.Dispose();
                return null;
            }
            string? server = PipePeer.ServerExe(pipe);
            if (server is not null && !PipePeer.SameExe(server, Environment.ProcessPath))
            {
                Log.Info($"Agente: o pipe é de outro programa ({server}); conexão recusada");
                pipe.Dispose();
                return null;
            }
            return new Connection(pipe);
        }

        public JsonObject Send(JsonObject request, Action<double>? progress, TimeSpan timeout)
        {
            _writer.WriteLine(request.ToJsonString());
            while (true)
            {
                using var cts = new CancellationTokenSource(timeout);
                string? line = _reader.ReadLineAsync(cts.Token).AsTask().GetAwaiter().GetResult();
                if (line is null) throw new IOException("o agente fechou a conexão");
                var reply = JsonNode.Parse(line)!.AsObject();
                if (AgentProtocol.IsProgress(reply))
                {
                    progress?.Invoke((double)reply["p"]!);
                    continue;
                }
                if ((bool?)reply["ok"] == true) return reply;
                string message = (string?)reply["erro"] ?? "erro desconhecido";
                if (reply["nvml"] is JsonNode code) throw new NvmlException((int)code, message);
                throw new AgentException(message);
            }
        }

        public void Dispose()
        {
            try { _writer.Dispose(); } catch (IOException) { }      // o pipe pode já estar quebrado
            try { _reader.Dispose(); } catch (IOException) { }
            _pipe.Dispose();
        }
    }
}
