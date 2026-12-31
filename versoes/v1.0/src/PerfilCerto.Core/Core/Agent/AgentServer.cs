using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json.Nodes;
using System.Threading;
using PerfilCerto.Hardware;

namespace PerfilCerto.Core.Agent;

/// <summary>
/// O agente: roda com administrador, sem janela, e faz pela janela só o que exige administrador
/// (BIOS da ASUS, clocks da placa, planos de energia, serviços da NVIDIA, ponto de
/// restauração e a troca do .exe na atualização). Só atende o próprio PerfilCerto (o mesmo .exe) e só a lista de AgentPolicy.
/// </summary>
public sealed class AgentServer
{
    private static readonly TimeSpan NvmlIdle = TimeSpan.FromSeconds(30);

    private readonly string _version;
    private readonly string _exe;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _hw = new();
    private AtkAcpiPort? _acpi;
    private bool _acpiTried;
    private Nvml? _nvml;
    private DateTime _nvmlUsed;
    private readonly FrameMeter _frames = new(pid => new FrameTrace(pid));

    public AgentServer(string version, string exe)
    {
        _version = version;
        _exe = exe;
    }

    /// <summary>Depois de uma atualização: o .exe novo, que deve ser aberto como agente.</summary>
    public string? RestartWith { get; private set; }

    /// <summary>Atende até pedirem para sair. Cada conexão tem a própria thread.</summary>
    public void Run()
    {
        Log.Info($"Agente {_version} iniciado ({_exe})");
        FrameTrace.StopSession();                      // de um agente anterior que caiu no meio de um jogo
        using var idle = new Timer(_ => { ReleaseIdleNvml(); _frames.StopIfIdle(); }, null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
        bool first = true;
        while (!_stop.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = CreatePipe(first);
                first = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Error("Agente: não foi possível abrir o pipe", ex);
                if (_stop.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(2))) break;
                continue;
            }
            try
            {
                pipe.WaitForConnectionAsync(_stop.Token).GetAwaiter().GetResult();
            }
            catch (Exception)
            {
                pipe.Dispose();
                break;
            }
            string? client = PipePeer.ClientExe(pipe);
            if (!PipePeer.SameExe(client, _exe))
            {
                Log.Info($"Agente: conexão recusada de {client ?? "processo desconhecido"}");
                pipe.Dispose();
                continue;
            }
            new Thread(() => Serve(pipe)) { IsBackground = true, Name = "agente-conexao" }.Start();
        }
        lock (_hw)
        {
            _nvml?.Dispose();
            _nvml = null;
            _acpi?.Dispose();
        }
        _frames.Dispose();
        Log.Info("Agente encerrado");
    }

    /// <summary>Só o usuário do PerfilCerto conecta (e ninguém pela rede); criar instâncias é dos administradores.</summary>
    private static NamedPipeServerStream CreatePipe(bool first)
    {
        var security = new PipeSecurity();
        using (var id = WindowsIdentity.GetCurrent())
            if (id.User is { } user)
                security.AddAccessRule(new PipeAccessRule(user,
                    PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance | PipeAccessRights.Synchronize, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        var options = PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None);
        return NamedPipeServerStreamAcl.Create(AgentProtocol.PipeName, PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, options, 0, 0, security);
    }

    private void Serve(NamedPipeServerStream pipe)
    {
        try
        {
            using (pipe)
            using (var lines = new PipeLines(pipe))
            {
                while (!_stop.IsCancellationRequested && lines.Read() is string line)
                {
                    JsonObject reply;
                    string op = "?";
                    try
                    {
                        var req = JsonNode.Parse(line)!.AsObject();
                        op = (string?)req["op"] ?? "?";
                        double last = -1;
                        reply = Handle(op, req, p =>
                        {
                            if (Math.Abs(p - last) < 0.01 && p < 1) return;      // uma linha por 1%
                            last = p;
                            lines.Write(AgentProtocol.Progress(p).ToJsonString());
                        });
                    }
                    catch (NvmlException ex) { reply = AgentProtocol.Fail(ex.Message, ex.Code); }
                    catch (Win32Exception ex) when (op is AgentProtocol.Acpi)
                    {
                        reply = AgentProtocol.Fail(ex.Message);     // a BIOS não tem esse dispositivo: resposta normal, não erro
                    }
                    catch (AgentException ex) when (op is AgentProtocol.Frames)
                    {
                        reply = AgentProtocol.Fail(ex.Message);     // já está no registro; o pedido volta a cada segundo
                    }
                    catch (Exception ex) when (ex is not (OutOfMemoryException or IOException))
                    {
                        Log.Error($"Agente: pedido '{op}' falhou", ex);
                        reply = AgentProtocol.Fail(ex.Message);
                    }
                    lines.Write(reply.ToJsonString());
                    if (op is AgentProtocol.Quit || (op is AgentProtocol.Update && RestartWith is not null))
                    {
                        _stop.Cancel();
                        return;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }    // a janela fechou a conexão
    }

    private JsonObject Handle(string op, JsonObject req, Action<double> progress)
    {
        switch (op)
        {
            case AgentProtocol.Hello:
                return AgentProtocol.Ok(new JsonObject { ["versao"] = _version, ["exe"] = _exe });

            case AgentProtocol.Acpi:
            {
                byte[] call = Convert.FromBase64String((string)req["b"]!);
                if (AgentPolicy.CheckAcpi(call) is string refused) return AgentProtocol.Fail(refused);
                bool ecoOn = BitConverter.ToUInt32(call, 0) == AsusAcpi.Devs && BitConverter.ToUInt32(call, 8) == AsusAcpi.GpuEco
                             && BitConverter.ToInt32(call, 12) == 1;
                if (ecoOn) ReleaseNvml();          // desligar a placa com a NVML aberta aqui falharia
                byte[] answer;
                lock (_hw)
                {
                    if (!_acpiTried)
                    {
                        _acpi = AtkAcpiPort.TryOpen();
                        _acpiTried = true;
                    }
                    if (_acpi is null) return AgentProtocol.Fail("Este notebook não tem a interface da BIOS da ASUS (ATKACPI).");
                    answer = _acpi.Call(call);
                }
                return AgentProtocol.Ok(new JsonObject { ["b"] = Convert.ToBase64String(answer) });
            }

            case AgentProtocol.Offset:
            {
                int type = (int)req["t"]!, mhz = (int)req["v"]!;
                if (AgentPolicy.CheckOffset(type, mhz) is string refused) return AgentProtocol.Fail(refused);
                WithNvml(n => n.SetOffsetHere(type, mhz));
                return AgentProtocol.Ok();
            }

            case AgentProtocol.Lock:
            {
                int max = (int)req["v"]!;
                if (AgentPolicy.CheckLock(max) is string refused) return AgentProtocol.Fail(refused);
                WithNvml(n => n.LockMaxClockHere(max));
                return AgentProtocol.Ok();
            }

            case AgentProtocol.Unlock:
                WithNvml(n => n.ResetLockedClockHere());
                return AgentProtocol.Ok();

            case AgentProtocol.PlanActivate:
                return Result(PowerPlans.ActivateHere(Guid.Parse((string)req["g"]!)));

            case AgentProtocol.PlanWrite:
            {
                Guid setting = Guid.Parse((string)req["s"]!);
                int value = (int)req["v"]!;
                if (AgentPolicy.CheckPowerWrite(setting, value) is string refused) return AgentProtocol.Fail(refused);
                return Result(PowerPlans.WriteProcessorHere(Guid.Parse((string)req["g"]!), setting, value));
            }

            case AgentProtocol.PlanCreate:
            {
                string name = (string)req["nome"]!;
                if (AgentPolicy.CheckPlanName(name) is string refused) return AgentProtocol.Fail(refused);
                return AgentProtocol.Ok(new JsonObject { ["g"] = PowerPlans.CreateHere(name)?.ToString() });
            }

            case AgentProtocol.Rescan:
                return AgentProtocol.Ok(new JsonObject { ["r"] = (int)DeviceRescan.RunLimited() });

            case AgentProtocol.GpuRestart:             // sem argumentos: o agente acha a placa sozinho
                if (!TestedModel.WritesAllowed) return AgentProtocol.Fail(TestedModel.BlockedText);
                ReleaseNvml();
                return AgentProtocol.Ok(new JsonObject { ["r"] = (int)NvidiaDevice.RestartHere() });

            case AgentProtocol.ServicesStop:
                ReleaseNvml();
                NvServices.StopAllHere();
                return AgentProtocol.Ok();

            case AgentProtocol.ServicesRestart:
                ReleaseNvml();
                NvServices.RestartAllHere();
                return AgentProtocol.Ok();

            case AgentProtocol.AsusDisable:
            {
                var before = AsusServices.DisableHere();
                var map = new JsonObject();
                foreach (var (name, start) in before) map[name] = start;
                Log.Info($"Agente: serviços da ASUS desativados ({string.Join(", ", before.Keys)})");
                return AgentProtocol.Ok(new JsonObject { ["antes"] = map });
            }

            case AgentProtocol.AsusRestore:
            {
                var before = req["antes"]!.AsObject().ToDictionary(kv => kv.Key, kv => (int)kv.Value!);
                if (AgentPolicy.CheckAsusRestore(before) is string refused) return AgentProtocol.Fail(refused);
                AsusServices.RestoreHere(before);
                Log.Info($"Agente: serviços da ASUS reativados ({string.Join(", ", before.Keys)})");
                return AgentProtocol.Ok();
            }

            case AgentProtocol.MachineValue:
            {
                string key = (string?)req["chave"] ?? "", name = (string?)req["nome"] ?? "";
                int? value = (int?)req["valor"];
                if (AgentPolicy.CheckMachineValue(key, name, value) is string refused) return AgentProtocol.Fail(refused);
                WindowsTweaks.SetMachineHere(key, name, value);
                Log.Info($"Agente: registro {name} = {(value?.ToString() ?? "padrão do Windows")}");
                return AgentProtocol.Ok();
            }

            case AgentProtocol.RestorePoint:           // sem argumentos: o texto e o tipo do ponto são fixos
            {
                if (!TestedModel.WritesAllowed) return AgentProtocol.Fail(TestedModel.BlockedText);
                var point = RestorePoint.CreateHere();
                Log.Info($"Agente: {point.Message}");
                return AgentProtocol.Ok(new JsonObject { ["r"] = point.Ok, ["texto"] = point.Message });
            }

            case AgentProtocol.Frames:                 // só leitura: as horas dos quadros desde o pedido anterior
            {
                int pid = (int)req["pid"]!;
                if (AgentPolicy.CheckFramesPid(pid) is string refused) return AgentProtocol.Fail(refused);
                var times = new JsonArray();
                foreach (long t in _frames.Read(pid)) times.Add(t);
                return AgentProtocol.Ok(new JsonObject { ["t"] = times });
            }

            case AgentProtocol.Update:
                return InstallUpdate(progress);

            case AgentProtocol.Quit:
                Log.Info("Agente: a janela pediu para encerrar");
                return AgentProtocol.Ok();

            default:
                return AgentProtocol.Fail($"pedido desconhecido: {op}");
        }
    }

    private static JsonObject Result(bool ok) => AgentProtocol.Ok(new JsonObject { ["r"] = ok });

    /// <summary>Baixa (do repositório fixo, com SHA-256), troca o .exe e avisa qual abrir.</summary>
    private JsonObject InstallUpdate(Action<double> progress)
    {
        var info = Updater.CheckAsync(_version).GetAwaiter().GetResult();
        if (info is null) return AgentProtocol.Fail("Nenhuma atualização disponível.");
        Log.Info($"Agente: baixando a versão {info.Version}");
        string exe;
        try
        {
            exe = Updater.Install(Updater.DownloadWithRetryAsync(info, new Inline(progress)).GetAwaiter().GetResult());
        }
        catch (IOException ex)      // quem chama trata IOException como "a janela fechou a conexão": o motivo se perderia
        {
            Log.Error("Agente: a atualização falhou", ex);
            return AgentProtocol.Fail(Files.Reason(ex));
        }
        Log.Info($"Agente: instalada a versão {info.Version}");
        RestartWith = exe;
        return AgentProtocol.Ok(new JsonObject { ["exe"] = exe, ["versao"] = info.Version });
    }

    /// <summary>A NVML do agente: aberta quando precisa, fechada depois de 30 s sem uso (a placa dorme).</summary>
    private void WithNvml(Action<Nvml> action)
    {
        lock (_hw)
        {
            for (int attempt = 1; ; attempt++)
            {
                _nvml ??= Nvml.TryOpen() ?? throw new AgentException($"A placa NVIDIA não respondeu ({Nvml.LastOpenError}).");
                _nvmlUsed = DateTime.UtcNow;
                try
                {
                    action(_nvml);
                    return;
                }
                catch (NvmlException ex) when (ex.Transient && attempt == 1)
                {
                    _nvml.Dispose();               // a placa foi religada: abre de novo
                    _nvml = null;
                }
            }
        }
    }

    private void ReleaseNvml()
    {
        lock (_hw)
        {
            _nvml?.Dispose();
            _nvml = null;
        }
    }

    private void ReleaseIdleNvml()
    {
        lock (_hw)
        {
            if (_nvml is not null && DateTime.UtcNow - _nvmlUsed > NvmlIdle)
            {
                _nvml.Dispose();
                _nvml = null;
            }
        }
    }

    /// <summary>Progresso repassado na hora, na mesma ordem (o Progress&lt;T&gt; do .NET mandaria para outras threads).</summary>
    private sealed class Inline : IProgress<double>
    {
        private readonly Action<double> _report;
        public Inline(Action<double> report) => _report = report;
        public void Report(double value) => _report(value);
    }
}
