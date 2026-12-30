using System;
using System.Security.Principal;
using System.Text.Json.Nodes;

namespace PerfilCerto.Core.Agent;

/// <summary>
/// A conversa entre a janela e o agente: uma linha JSON por pedido e uma por resposta, num pipe
/// do Windows que só o usuário do PerfilCerto abre. Uma resposta tem "ok"; durante a atualização,
/// linhas com só "p" (0 a 1) contam o progresso antes da resposta.
/// </summary>
public static class AgentProtocol
{
    public const string Hello = "ola", Acpi = "acpi", Offset = "offset", Lock = "travar", Unlock = "destravar",
        PlanActivate = "plano.ativar", PlanWrite = "plano.gravar", PlanCreate = "plano.criar",
        Rescan = "hardware.procurar", GpuRestart = "placa.reiniciar", ServicesStop = "servicos.parar", ServicesRestart = "servicos.reiniciar",
        AsusDisable = "asus.desativar", AsusRestore = "asus.restaurar", MachineValue = "registro.maquina",
        RestorePoint = "restauracao.criar", Frames = "quadros",
        Update = "atualizar", Quit = "sair";

    /// <summary>Um pipe por usuário do Windows.</summary>
    public static string PipeName { get; } = "PerfilCerto.agente." + UserSid();

    public static JsonObject Request(string op, JsonObject? args = null)
    {
        var o = args ?? new JsonObject();
        o["op"] = op;
        return o;
    }

    public static JsonObject Ok(JsonObject? data = null)
    {
        var o = data ?? new JsonObject();
        o["ok"] = true;
        return o;
    }

    public static JsonObject Fail(string message, int? nvmlCode = null)
    {
        var o = new JsonObject { ["ok"] = false, ["erro"] = message };
        if (nvmlCode is int c) o["nvml"] = c;
        return o;
    }

    public static JsonObject Progress(double fraction) => new() { ["p"] = Math.Round(fraction, 3) };

    public static bool IsProgress(JsonObject o) => o["ok"] is null && o["p"] is not null;

    private static string UserSid()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return id.User?.Value ?? "sem-usuario";
        }
        catch (Exception) { return "sem-usuario"; }
    }
}

/// <summary>O agente recusou ou não conseguiu fazer o pedido.</summary>
public sealed class AgentException : Exception
{
    public AgentException(string message) : base(message) { }
}
